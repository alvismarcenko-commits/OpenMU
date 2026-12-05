// <copyright file="PostgreSqlVipStatus.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace AetherMarketplaceGameServer;

using System.Threading;
using MUnique.OpenMU.GameLogic;
using Npgsql;
using IIdentifiable = MUnique.OpenMU.Persistence.IIdentifiable;

/// <summary>Reads the current VIP expiry for a connected Alpha account.</summary>
/// <param name="dataSource">The trusted Realm-scoped PostgreSQL source.</param>
/// <param name="realm">The configured Realm.</param>
/// <param name="nonce">The isolated VIP binding nonce.</param>
public sealed class PostgreSqlVipStatus(NpgsqlDataSource dataSource, string realm, Guid nonce)
{
    /// <summary>Reads the active entitlement without caching access across expiry or reconnect.</summary>
    /// <param name="player">The server-owned player session.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The UTC expiry, or null when no active entitlement can be read for this session.</returns>
    public ValueTask<DateTime?> ReadActiveExpiryAsync(Player player, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(player);
        return player.RunPersistenceExclusiveAsync<DateTime?>(
            async () =>
            {
                if (!player.IsConnected || player.IsTemplatePlayer
                    || player.PlayerState.CurrentState != PlayerState.EnteredWorld
                    || player.Account is not IIdentifiable account || account.Id == Guid.Empty)
                {
                    return null;
                }

                await using var command = dataSource.CreateCommand(
                    "SELECT aether_vip.active_expiry_alpha(@realm,@nonce,@account)");
                command.Parameters.AddWithValue("realm", realm);
                command.Parameters.AddWithValue("nonce", nonce);
                command.Parameters.AddWithValue("account", account.Id);
                return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is DateTime expires
                    ? expires
                    : null;
            },
            cancellationToken);
    }
}
