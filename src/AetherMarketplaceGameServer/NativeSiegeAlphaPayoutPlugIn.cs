// <copyright file="NativeSiegeAlphaPayoutPlugIn.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace AetherMarketplaceGameServer;

using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Extensions.Logging;
using MUnique.OpenMU.GameLogic;
using MUnique.OpenMU.GameLogic.CastleSiege;
using MUnique.OpenMU.GameLogic.PlugIns;
using MUnique.OpenMU.PlugIns;
using Npgsql;
using NpgsqlTypes;

/// <summary>Connects an observed scheduled Crown outcome to the explicitly bound Alpha C settlement.</summary>
[PlugIn]
[Guid("93E85B70-57F0-4D67-B7CC-69C664BCAB37")]
public sealed class NativeSiegeAlphaPayoutPlugIn : ICastleSiegeResultPersistencePlugIn, IPeriodicTaskPlugIn, IDisabledByDefault
{
    private readonly SemaphoreSlim _drainGate = new(1, 1);
    private DateTime _nextDrainAttemptUtc;

    /// <inheritdoc />
    public async ValueTask PersistResultAsync(IGameContext gameContext, DateTime endUtc, Guid? winner)
    {
        if (GetBinding(gameContext) is not { } binding)
        {
            return;
        }

        var key = FormattableString.Invariant($"aether:siege:{binding.Realm}:{endUtc.Ticks}");
        var cycle = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));
        var outbox = new SiegePayoutOutbox(binding.Directory, this._drainGate);
        await outbox.RecordResultAsync(new SiegePayoutOutbox.PendingPayout(endUtc.Ticks, cycle, winner)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void ForceStart()
    {
        // Only a witnessed Castle Siege outcome can enqueue an award.
    }

    /// <inheritdoc />
    public async ValueTask ExecuteTaskAsync(GameContext gameContext)
    {
        if (DateTime.UtcNow < this._nextDrainAttemptUtc || GetBinding(gameContext) is not { } binding)
        {
            return;
        }

        try
        {
            var outbox = new SiegePayoutOutbox(binding.Directory, this._drainGate);
            await outbox.RecoverResultsAsync().ConfigureAwait(false);
            await outbox.DrainAsync(payout => SettleAsync(gameContext, binding.Dsn, binding.Realm, binding.Nonce, payout)).ConfigureAwait(false);
        }
        catch (NpgsqlException exception)
        {
            this._nextDrainAttemptUtc = DateTime.UtcNow.AddSeconds(15);
            gameContext.LoggerFactory.CreateLogger<NativeSiegeAlphaPayoutPlugIn>()
                .LogWarning(exception, "Alpha Siege settlement failed for {Realm}; the queued result will be retried.", binding.Realm);
        }
    }

    /// <summary>Checks that distinct connections attest the same settlement database.</summary>
    /// <param name="native">The native persistence identity.</param>
    /// <param name="settlement">The payout connection identity.</param>
    /// <returns>Whether both attest the same database.</returns>
    internal static bool MatchesSettlementDatabase(string? native, string? settlement)
        => !string.IsNullOrEmpty(native) && string.Equals(native, settlement, StringComparison.Ordinal);

    /// <summary>Settles a pending result after matching the two database identities.</summary>
    /// <param name="gameContext">The native game context.</param>
    /// <param name="dsn">The restricted PostgreSQL settlement connection.</param>
    /// <param name="realm">The configured Realm.</param>
    /// <param name="nonce">The configured Realm binding.</param>
    /// <param name="payout">The pending witnessed payout.</param>
    internal static async Task SettleAsync(IGameContext gameContext, string dsn, string realm, Guid nonce, SiegePayoutOutbox.PendingPayout payout)
    {
        await using var connection = new NpgsqlConnection(dsn);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        using var nativeContext = gameContext.PersistenceContextProvider.CreateNewPlayerContext(gameContext.Configuration);
        var nativeDatabase = await nativeContext.GetMarketplaceSettlementDatabaseAsync().ConfigureAwait(false);
        command.CommandText = "SELECT json_build_array(current_database(), inet_server_addr(), inet_server_port(), store_id)::text FROM aether_marketplace.native_delivery_store WHERE singleton";
        if (!MatchesSettlementDatabase(nativeDatabase, await command.ExecuteScalarAsync().ConfigureAwait(false) as string))
        {
            throw new NpgsqlException("Native Siege and settlement database identities do not match.");
        }

        command.CommandText = "SELECT aether_marketplace.settle_siege_alpha_c(@realm,@nonce,@cycle,@winner,false)";
        command.Parameters.AddWithValue("realm", realm);
        command.Parameters.AddWithValue("nonce", nonce);
        command.Parameters.AddWithValue("cycle", payout.Cycle);
        command.Parameters.AddWithValue("winner", NpgsqlDbType.Uuid, (object?)payout.Winner ?? DBNull.Value);
        await command.ExecuteScalarAsync().ConfigureAwait(false);
    }

    private static Binding? GetBinding(IGameContext gameContext)
    {
        var realm = Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_REALM");
        if (gameContext is not IGameServerContext server
            || Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_MODE") != "isolated-alpha-c"
            || !byte.TryParse(Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_SERVER"), NumberStyles.None, CultureInfo.InvariantCulture, out var serverId)
            || server.Id != serverId
            || realm is not ("Origin" or "Legacy" or "Evolution" or "Ascension")
            || !Guid.TryParse(Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_NONCE"), out var nonce)
            || nonce == Guid.Empty
            || Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_OUTBOX") is not { Length: > 0 } directory
            || !Path.IsPathFullyQualified(directory)
            || !Directory.Exists(directory)
            || Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_DSN") is not { Length: > 0 } dsn)
        {
            return null;
        }

        var settings = new NpgsqlConnectionStringBuilder(dsn) { Timeout = 3, CommandTimeout = 5 };
        if (settings.Host is not ("127.0.0.1" or "::1"))
        {
            return null;
        }

        // Binding-specific directories keep stale requests from following a Realm or DB change.
        return new Binding(settings.ConnectionString, realm, nonce, Path.Combine(directory, $"{realm}-{nonce:N}"));
    }

    private sealed record Binding(string Dsn, string Realm, Guid Nonce, string Directory);
}
