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
public sealed class NativeSiegeAlphaPayoutPlugIn : ICastleSiegeStateChangedPlugIn, IPeriodicTaskPlugIn, IDisabledByDefault
{
    private readonly SemaphoreSlim _drainGate = new(1, 1);
    private DateTime _nextDrainAttemptUtc;

    /// <inheritdoc />
    public async ValueTask CastleSiegeStateChangedAsync(IGameContext gameContext, CastleSiegeContext castleSiege, MUnique.OpenMU.DataModel.Configuration.CastleSiegeState previousState)
    {
        if (castleSiege.CompletedScheduledBattle is not { } result || GetBinding(gameContext) is not { } binding)
        {
            return;
        }

        var key = FormattableString.Invariant($"aether:siege:{binding.Realm}:{result.EndUtc.Ticks}");
        var cycle = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));
        var outbox = new SiegePayoutOutbox(binding.Directory, this._drainGate);
        await outbox.EnqueueAsync(new SiegePayoutOutbox.PendingPayout(result.EndUtc.Ticks, cycle, result.Winner)).ConfigureAwait(false);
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
            await outbox.DrainAsync(payout => SettleAsync(binding, payout)).ConfigureAwait(false);
        }
        catch (NpgsqlException exception)
        {
            this._nextDrainAttemptUtc = DateTime.UtcNow.AddSeconds(15);
            gameContext.LoggerFactory.CreateLogger<NativeSiegeAlphaPayoutPlugIn>()
                .LogWarning(exception, "Alpha Siege settlement failed for {Realm}; the queued result will be retried.", binding.Realm);
        }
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

    private static async Task SettleAsync(Binding binding, SiegePayoutOutbox.PendingPayout payout)
    {
        await using var connection = new NpgsqlConnection(binding.Dsn);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT aether_marketplace.settle_siege_alpha_c(@realm,@nonce,@cycle,@winner,false)";
        command.Parameters.AddWithValue("realm", binding.Realm);
        command.Parameters.AddWithValue("nonce", binding.Nonce);
        command.Parameters.AddWithValue("cycle", payout.Cycle);
        command.Parameters.AddWithValue("winner", NpgsqlDbType.Uuid, (object?)payout.Winner ?? DBNull.Value);
        await command.ExecuteScalarAsync().ConfigureAwait(false);
    }

    private sealed record Binding(string Dsn, string Realm, Guid Nonce, string Directory);
}
