// <copyright file="IPlayerMapAccessPlugIn.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.GameLogic.PlugIns;

using System.Runtime.InteropServices;
using MUnique.OpenMU.DataModel.Configuration;
using MUnique.OpenMU.PlugIns;

/// <summary>Checks access before a player enters a map.</summary>
[Guid("778D7053-BB46-43C5-A746-1AA551A96878")]
[PlugInPoint("Player map access", "Checks access before a player enters a map.")]
public interface IPlayerMapAccessPlugIn
{
    /// <summary>Determines whether the player may enter the destination.</summary>
    /// <param name="player">The player requesting access.</param>
    /// <param name="destination">The destination map.</param>
    /// <param name="access">The shared decision for this destination.</param>
    ValueTask CheckAccessAsync(Player player, GameMapDefinition destination, PlayerMapAccess access);
}

/// <summary>Collects denials from the map access policies.</summary>
public sealed class PlayerMapAccess
{
    /// <summary>Gets whether an access policy denied entry.</summary>
    public bool IsDenied { get; private set; }

    /// <summary>Denies entry to the destination map.</summary>
    public void Deny() => this.IsDenied = true;
}
