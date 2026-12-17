// <copyright file="PlayerPopulation.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.GameLogic;

/// <summary>A snapshot of the sessions which use a server slot.</summary>
/// <param name="Humans">Human sessions in the game world.</param>
/// <param name="Bots">Native bot sessions.</param>
/// <param name="OfflineHumans">Human-run offline attack sessions.</param>
/// <param name="WaitingHumans">Human connections which have yet to enter the world.</param>
public sealed record PlayerPopulation(int Humans, int Bots, int OfflineHumans, int WaitingHumans = 0)
{
    /// <summary>Gets the total number of occupied slots.</summary>
    public int Connections => this.Humans + this.Bots + this.OfflineHumans + this.WaitingHumans;
}
