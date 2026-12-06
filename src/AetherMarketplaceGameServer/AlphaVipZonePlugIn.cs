// <copyright file="AlphaVipZonePlugIn.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace AetherMarketplaceGameServer;

using System.Runtime.InteropServices;
using MUnique.OpenMU.DataModel.Configuration;
using MUnique.OpenMU.DataModel.Entities;
using MUnique.OpenMU.GameLogic;
using MUnique.OpenMU.GameLogic.PlayerActions;
using MUnique.OpenMU.GameLogic.PlugIns;
using MUnique.OpenMU.GameLogic.PlugIns.ChatCommands;
using MUnique.OpenMU.PlugIns;
using Npgsql;

/// <summary>Enforces Alpha VIP access on the configured isolated map.</summary>
[Guid("8245C974-E47C-4D26-9F5D-2CF377018241")]
[PlugIn]
[ChatCommandHelp("/alphavipzone")]
public sealed class AlphaVipZonePlugIn : IPlayerMapAccessPlugIn, IPeriodicTaskPlugIn, IChatCommandPlugIn, IDisabledByDefault
{
    /// <inheritdoc />
    public string Key => "/alphavipzone";

    /// <inheritdoc />
    public CharacterStatus MinCharacterStatusRequirement => CharacterStatus.Normal;

    /// <inheritdoc />
    public async ValueTask CheckAccessAsync(Player player, GameMapDefinition destination, PlayerMapAccess access)
    {
        if (!await CanEnterAsync(player, destination).ConfigureAwait(false))
        {
            access.Deny();
        }
    }

    /// <inheritdoc />
    public async ValueTask HandleCommandAsync(Player player, string command)
    {
        if (player.PlayerState.CurrentState != PlayerState.EnteredWorld || !player.IsAlive
            || player.TradingPartner is not null || player.OpenedNpc is not null)
        {
            return;
        }

        if (!TryGetMapNumber(out var zone)
            || await player.GameContext.GetMapAsync(zone).ConfigureAwait(false) is not { SafeZoneSpawnGate: { } gate })
        {
            await player.ShowBlueMessageAsync("Alpha VIP zone unavailable.").ConfigureAwait(false);
            return;
        }

        await player.WarpToAsync(gate).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask ExecuteTaskAsync(GameContext gameContext)
    {
        if (!TryGetMapNumber(out var zone))
        {
            return;
        }

        var players = await gameContext.GetPlayersAsync().ConfigureAwait(false);
        foreach (var player in players)
        {
            if (player.CurrentMap?.Definition is not { } map || map.Number != zone
                || player.PlayerState.CurrentState != PlayerState.EnteredWorld
                || await CanEnterAsync(player, map).ConfigureAwait(false)
                || player.CurrentMap?.Definition != map)
            {
                continue;
            }

            var home = player.SelectedCharacter?.CharacterClass?.HomeMap;
            if (home is { IsActive: true } && home.Number != zone && home.GetSafezoneGate() is { } gate)
            {
                await player.ShowBlueMessageAsync("Alpha VIP zone access expired.").ConfigureAwait(false);
                await player.WarpToAsync(gate).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public void ForceStart()
    {
        // The entitlement is checked on every scheduled tick.
    }

    private static async ValueTask<bool> CanEnterAsync(Player player, GameMapDefinition destination)
    {
        if (!TryGetMapNumber(out var zone) || destination.Number != zone)
        {
            return true;
        }

        if (Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_MODE") != "isolated-alpha-c"
            || player.GameContext is not IGameServerContext server
            || !byte.TryParse(Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_SERVER"), out var configuredServer)
            || server.Id != configuredServer
            || Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_REALM") is not { } realm
            || !Guid.TryParse(Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_NONCE"), out var nonce)
            || Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_DSN") is not { Length: > 0 } dsn)
        {
            return false;
        }

        var settings = new NpgsqlConnectionStringBuilder(dsn) { Timeout = 2, CommandTimeout = 2 };
        if (settings.Host is not ("127.0.0.1" or "::1"))
        {
            return false;
        }

        try
        {
            await using var source = NpgsqlDataSource.Create(settings.ConnectionString);
            return await new PostgreSqlVipStatus(source, realm, nonce).ReadActiveExpiryAsync(player).ConfigureAwait(false) is not null;
        }
        catch (NpgsqlException)
        {
            return false;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private static bool TryGetMapNumber(out ushort mapNumber)
        => ushort.TryParse(Environment.GetEnvironmentVariable("AETHER_ALPHA_VIP_MAP"), out mapNumber) && mapNumber != 0;
}
