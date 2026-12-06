// <copyright file="AlphaEconomyChatCommands.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace AetherMarketplaceGameServer;

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using MUnique.OpenMU.DataModel.Entities;
using MUnique.OpenMU.GameLogic;
using MUnique.OpenMU.GameLogic.PlugIns.ChatCommands;
using MUnique.OpenMU.PlugIns;
using Npgsql;

/// <summary>Displays the current member's Guild Treasury in the native client.</summary>
[Guid("a83566a3-9755-4c69-a604-30ea31871156")]
[PlugIn]
[ChatCommandHelp("/guildtreasury")]
public sealed class AlphaEconomyChatCommands : IChatCommandPlugIn, IDisabledByDefault
{
    /// <inheritdoc />
    public string Key => "/guildtreasury";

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

        var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var graphical = parts.Length >= 2 && parts[1] == "ui";
        var page = 1;
        if (graphical && (parts.Length > 3 || (parts.Length == 3 && (!int.TryParse(parts[2], out page) || page is < 1 or > 50))))
        {
            await player.ShowBlueMessageAsync("GT14|denied").ConfigureAwait(false);
            return;
        }

        if (!graphical && (parts.Length > 2 || (parts.Length == 2 && (!int.TryParse(parts[1], out var index) || index is < 1 or > 50))))
        {
            await player.ShowBlueMessageAsync("Usage: /guildtreasury [award 1-50]").ConfigureAwait(false);
            return;
        }

        await using var source = NpgsqlDataSource.Create(settings.ConnectionString);
        var treasury = new PostgreSqlGuildTreasuryRead(source, realm, nonce);
        var response = await treasury.ReadAsync(player).ConfigureAwait(false);
        if (response is null)
        {
            await player.ShowBlueMessageAsync(graphical ? "GT14|denied" : "Guild Treasury unavailable for this character.").ConfigureAwait(false);
            return;
        }

        using var json = JsonDocument.Parse(response);
        var root = json.RootElement;
        var awards = root.GetProperty("awards");
        if (graphical)
        {
            await ShowGraphicalPageAsync(player, realm, root, awards, page).ConfigureAwait(false);
            return;
        }

        if (parts.Length == 1)
        {
            var headline = FormattableString.Invariant(
                $"Guild Treasury: {root.GetProperty("guildName").GetString()} | {realm} | {root.GetProperty("balanceAc").GetInt64()} AC");
            await player.ShowBlueMessageAsync(headline).ConfigureAwait(false);
            await player.ShowBlueMessageAsync($"Role: {root.GetProperty("role").GetString()} | Awards: {awards.GetArrayLength()}. /guildtreasury 1-50").ConfigureAwait(false);
            return;
        }

        var requested = int.Parse(parts[1], CultureInfo.InvariantCulture);
        if (requested > awards.GetArrayLength())
        {
            await player.ShowBlueMessageAsync("Guild Treasury award unavailable.").ConfigureAwait(false);
            return;
        }

        var award = awards[requested - 1];
        var date = award.GetProperty("recorded_at").GetDateTimeOffset().UtcDateTime;
        await player.ShowBlueMessageAsync(FormattableString.Invariant($"Award {requested}: {award.GetProperty("amount").GetInt64()} AC | {date:u}")).ConfigureAwait(false);
        await player.ShowBlueMessageAsync($"Cycle: {award.GetProperty("cycle_id").GetString()}").ConfigureAwait(false);
        await player.ShowBlueMessageAsync($"Transaction: {award.GetProperty("operation_id").GetString()}").ConfigureAwait(false);
    }

    private static async ValueTask ShowGraphicalPageAsync(Player player, string realm, JsonElement root, JsonElement awards, int requested)
    {
        var count = awards.GetArrayLength();
        var page = Math.Clamp(requested, 1, Math.Max(count, 1));
        var guild = root.GetProperty("guildName").GetString()?.Replace('|', ' ');
        var role = root.GetProperty("role").GetString();
        var balance = root.GetProperty("balanceAc").GetInt64();
        var header = FormattableString.Invariant($"GT14|{guild}|{realm}|{balance}|{role}|{page}|{count}");
        if (count == 0)
        {
            await player.ShowBlueMessageAsync(header).ConfigureAwait(false);
            return;
        }

        var award = awards[page - 1];
        var date = award.GetProperty("recorded_at").GetDateTimeOffset().UtcDateTime;
        var detail = FormattableString.Invariant($"|{date:u}|{award.GetProperty("amount").GetInt64()}|{award.GetProperty("cycle_id").GetString()}|{award.GetProperty("operation_id").GetString()}");
        await player.ShowBlueMessageAsync(header + detail).ConfigureAwait(false);
    }
}
