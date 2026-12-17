// <copyright file="ServerStatistics.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Web.AdminPanel.Services;

using MUnique.OpenMU.GameLogic;
using MUnique.OpenMU.GameServer;
using MUnique.OpenMU.Interfaces;

/// <summary>
/// Calculates statistics about the <see cref="IManageableServer"/>s.
/// </summary>
public static class ServerStatistics
{
    /// <summary>
    /// Gets the number of players which are online on the game servers.
    /// </summary>
    /// <param name="servers">The servers.</param>
    /// <returns>The number of players which are online on the game servers.</returns>
    public static int GetOnlinePlayerCount(IEnumerable<IManageableServer> servers)
    {
        return servers
            .Where(s => s.Type == ServerType.GameServer && s.ServerState != ServerState.Timeout)
            .Sum(s => s.CurrentConnections);
    }

    /// <summary>
    /// Gets the number of players which can be online on the started game servers.
    /// </summary>
    /// <param name="servers">The servers.</param>
    /// <returns>
    /// The number of players which can be online on the started game servers;
    /// or <c>null</c>, if one of them doesn't limit the number of players.
    /// </returns>
    public static int? GetPlayerCapacity(IEnumerable<IManageableServer> servers)
    {
        long capacity = 0;
        foreach (var server in servers.Where(s => s.Type == ServerType.GameServer && s.ServerState == ServerState.Started))
        {
            if (server.MaximumConnections == int.MaxValue)
            {
                return null;
            }

            capacity += server.MaximumConnections;
        }

        return (int)Math.Min(capacity, int.MaxValue);
    }

    /// <summary>Returns classified counts when each game server can be observed.</summary>
    /// <param name="servers">The managed servers.</param>
    /// <returns>The counts, or null when the population is unknown.</returns>
    public static PlayerPopulation? GetPopulation(IEnumerable<IManageableServer> servers)
    {
        var gameServers = servers.Where(server => server.Type == ServerType.GameServer).ToArray();
        if (gameServers.Length == 0 || gameServers.Any(server => server is not GameServer || server.ServerState != ServerState.Started))
        {
            return null;
        }

        var populations = gameServers.Cast<GameServer>().Select(server => server.Population).ToArray();
        if (populations.Any(p => p is null))
        {
            return null;
        }

        return new(populations.Sum(p => p!.Humans), populations.Sum(p => p!.Bots), populations.Sum(p => p!.OfflineHumans), populations.Sum(p => p!.WaitingHumans));
    }
}
