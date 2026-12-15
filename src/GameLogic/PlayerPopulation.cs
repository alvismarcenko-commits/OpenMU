// <copyright file="PlayerPopulation.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.GameLogic;

/// <summary>A snapshot of the three player session populations.</summary>
/// <param name="Humans">Connected human sessions.</param>
/// <param name="Bots">Native bot sessions.</param>
/// <param name="OfflineHumans">Human-run offline attack sessions.</param>
public sealed record PlayerPopulation(int Humans, int Bots, int OfflineHumans);
