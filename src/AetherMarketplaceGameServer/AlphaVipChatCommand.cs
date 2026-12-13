// <copyright file="AlphaVipChatCommand.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace AetherMarketplaceGameServer;

using System.Globalization;
using System.Runtime.InteropServices;
using MUnique.OpenMU.DataModel.Entities;
using MUnique.OpenMU.GameLogic;
using MUnique.OpenMU.GameLogic.PlugIns.ChatCommands;
using MUnique.OpenMU.PlugIns;
using Npgsql;
using IIdentifiable = MUnique.OpenMU.Persistence.IIdentifiable;

/// <summary>Offers isolated Alpha VIP purchases and live entitlement status.</summary>
[Guid("45409679-5142-4516-a41b-7ecbbeb4095b")]
[PlugIn]
[ChatCommandHelp("/alphavip [7|30 request-id]")]
public sealed class AlphaVipChatCommand : IChatCommandPlugIn, IDisabledByDefault
{
    /// <inheritdoc />
    public string Key => "/alphavip";

    /// <inheritdoc />
    public CharacterStatus MinCharacterStatusRequirement => CharacterStatus.Normal;

    /// <inheritdoc />
    public async ValueTask HandleCommandAsync(Player player, string command)
    {
        if (Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_MODE") != "isolated-alpha-c"
            || player.GameContext is not IGameServerContext server
            || !byte.TryParse(Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_SERVER"), out var configuredServer)
            || server.Id != configuredServer
            || Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_REALM") is not { } realm
            || !Guid.TryParse(Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_NONCE"), out var nonce)
            || Environment.GetEnvironmentVariable("AETHER_SIEGE_ALPHA_DSN") is not { Length: > 0 } dsn)
        {
            return;
        }

        var settings = new NpgsqlConnectionStringBuilder(dsn) { Timeout = 3, CommandTimeout = 5 };
        if (settings.Host is not ("127.0.0.1" or "::1"))
        {
            return;
        }

        await using var source = NpgsqlDataSource.Create(settings.ConnectionString);
        var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1)
        {
            var expiry = await new PostgreSqlVipStatus(source, realm, nonce).ReadActiveExpiryAsync(player).ConfigureAwait(false);
            await player.ShowBlueMessageAsync(expiry is { } utc
                ? FormattableString.Invariant($"Alpha VIP active until {utc:u}")
                : "Alpha VIP inactive.").ConfigureAwait(false);
            return;
        }

        if (parts.Length != 3 || !short.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var days)
            || days is not (7 or 30) || !Guid.TryParse(parts[2], out var request) || request == Guid.Empty)
        {
            await player.ShowBlueMessageAsync("Usage: /alphavip [7|30 request-id]").ConfigureAwait(false);
            return;
        }

        var message = await player.RunPersistenceExclusiveAsync(async () =>
        {
            if (!player.IsConnected || player.IsTemplatePlayer || player.PlayerState.CurrentState != PlayerState.EnteredWorld
                || player.Account is not { } account || account is not IIdentifiable identity || identity.Id == Guid.Empty
                || player.TradingPartner is not null || player.OpenedNpc is not null)
            {
                return "Alpha VIP unavailable in this state.";
            }

            try
            {
                await using var db = await source.OpenConnectionAsync().ConfigureAwait(false);
                await using var transaction = await db.BeginTransactionAsync().ConfigureAwait(false);
                await using var buy = new NpgsqlCommand("SELECT aether_vip.buy_alpha(@realm,@nonce,@account,@request,@days)", db, transaction);
                buy.Parameters.AddWithValue("realm", realm);
                buy.Parameters.AddWithValue("nonce", nonce);
                buy.Parameters.AddWithValue("account", identity.Id);
                buy.Parameters.AddWithValue("request", request);
                buy.Parameters.AddWithValue("days", days);
                var expiry = (DateTime)(await buy.ExecuteScalarAsync().ConfigureAwait(false)
                    ?? throw new InvalidOperationException("No VIP purchase result."));

                await using var balance = new NpgsqlCommand("SELECT \"WCoinC\" FROM data.\"Account\" WHERE \"Id\"=@account", db, transaction);
                balance.Parameters.AddWithValue("account", identity.Id);
                var remaining = (int)(await balance.ExecuteScalarAsync().ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Missing VIP account balance."));
                await transaction.CommitAsync().ConfigureAwait(false);
                account.WCoinC = remaining;
                return FormattableString.Invariant($"Alpha VIP purchase: {days} days | WCoinC {remaining} | {expiry:u}");
            }
            catch (PostgresException exception) when (exception.SqlState == "P0001" && exception.MessageText == "VIP is already active")
            {
                return "Alpha VIP is already active.";
            }
            catch (PostgresException exception) when (exception.SqlState == "P0001" && exception.MessageText == "Insufficient WCoin C")
            {
                return "Alpha VIP insufficient WCoinC.";
            }
        }).ConfigureAwait(false);

        await player.ShowBlueMessageAsync(message).ConfigureAwait(false);
    }
}
