// <copyright file="NativeSiegeAlphaPayoutPlugIn.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace AetherMarketplaceGameServer;

using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using MUnique.OpenMU.GameLogic;
using MUnique.OpenMU.GameLogic.CastleSiege;
using MUnique.OpenMU.GameLogic.PlugIns;
using MUnique.OpenMU.PlugIns;
using Npgsql;
using NpgsqlTypes;

/// <summary>Connects an observed scheduled Crown outcome to the explicitly bound Alpha C settlement.</summary>
[PlugIn]
[Guid("93E85B70-57F0-4D67-B7CC-69C664BCAB37")]
public sealed class NativeSiegeAlphaPayoutPlugIn : ICastleSiegeStateChangedPlugIn, IDisabledByDefault
{
    /// <inheritdoc />
    public async ValueTask CastleSiegeStateChangedAsync(IGameContext gameContext, CastleSiegeContext castleSiege, MUnique.OpenMU.DataModel.Configuration.CastleSiegeState previousState)
    {
        var realm = Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_REALM");
        if (castleSiege.CompletedScheduledBattle is not { } result
            || gameContext is not IGameServerContext server
            || Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_MODE") != "isolated-alpha-c"
            || !byte.TryParse(Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_SERVER"), NumberStyles.None, CultureInfo.InvariantCulture, out var serverId)
            || server.Id != serverId
            || realm is not ("Origin" or "Legacy" or "Evolution" or "Ascension")
            || !Guid.TryParse(Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_NONCE"), out var nonce)
            || nonce == Guid.Empty
            || Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_DSN") is not { Length: > 0 } dsn)
        {
            return;
        }

        var settings = new NpgsqlConnectionStringBuilder(dsn);
        if (settings.Host is not ("127.0.0.1" or "::1"))
        {
            return;
        }

        var key = FormattableString.Invariant($"aether:siege:{realm}:{result.EndUtc.Ticks}");
        var cycle = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));
        await using var connection = new NpgsqlConnection(settings.ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT aether_marketplace.settle_siege_alpha_c(@realm,@nonce,@cycle,@winner,false)";
        command.Parameters.AddWithValue("realm", realm);
        command.Parameters.AddWithValue("nonce", nonce);
        command.Parameters.AddWithValue("cycle", cycle);
        command.Parameters.AddWithValue("winner", NpgsqlDbType.Uuid, (object?)result.Winner ?? DBNull.Value);
        await command.ExecuteScalarAsync().ConfigureAwait(false);
    }
}
