// <copyright file="PlayerCountSample.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Web.AdminPanel.Operations;

/// <summary>A sample of the online player count.</summary>
/// <param name="Timestamp">The timestamp.</param>
/// <param name="PlayerCount">The playercount.</param>
/// <param name="Humans">Connected humans, if known.</param>
/// <param name="Bots">Native bots, if known.</param>
/// <param name="OfflineHumans">Offline human sessions, if known.</param>
/// <param name="WaitingHumans">Human connections which have yet to enter the world, if known.</param>
public sealed record PlayerCountSample(DateTime Timestamp, int PlayerCount, int? Humans = null, int? Bots = null, int? OfflineHumans = null, int? WaitingHumans = null);
