// <copyright file="PostgreSqlGuildTreasuryRead.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace AetherMarketplaceGameServer;

using System.Threading;
using MUnique.OpenMU.GameLogic;
using Npgsql;

/// <summary>Reads the Guild treasury for the connected character in the configured Alpha Realm.</summary>
/// <param name="dataSource">The trusted Realm-scoped PostgreSQL source.</param>
/// <param name="realm">The configured Realm.</param>
/// <param name="nonce">The isolated Alpha binding nonce.</param>
public sealed class PostgreSqlGuildTreasuryRead(NpgsqlDataSource dataSource, string realm, Guid nonce)
{
    /// <summary>Reads the current Guild and recent awards of an authenticated native player.</summary>
    /// <param name="player">The server-owned player session.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The read-only JSON response, or null when the character is ineligible.</returns>
    public ValueTask<string?> ReadAsync(Player player, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(player);
        return player.RunPersistenceExclusiveAsync<string?>(
            async () =>
            {
                if (!player.IsConnected || player.IsTemplatePlayer
                    || player.PlayerState.CurrentState != PlayerState.EnteredWorld
                    || player.SelectedCharacter is not { } character || character.Id == Guid.Empty)
                {
                    return null;
                }

                await using var command = dataSource.CreateCommand(
                    "SELECT aether_marketplace.read_guild_treasury_alpha(@realm,@nonce,@character)::text");
                command.Parameters.AddWithValue("realm", realm);
                command.Parameters.AddWithValue("nonce", nonce);
                command.Parameters.AddWithValue("character", character.Id);
                return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
            },
            cancellationToken);
    }
}
