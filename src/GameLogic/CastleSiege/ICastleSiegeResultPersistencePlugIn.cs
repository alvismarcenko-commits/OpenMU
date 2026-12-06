// <copyright file="ICastleSiegeResultPersistencePlugIn.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.GameLogic.CastleSiege;

using System.Runtime.InteropServices;
using MUnique.OpenMU.PlugIns;

/// <summary>Persists a native scheduled Siege result before the finishing transition is published.</summary>
[Guid("D2F5D17A-CC22-482C-B231-D9E0C8405B2A")]
[PlugInPoint("Castle Siege result persistence", "Persists the scheduled battle result before publishing the end transition.")]
public interface ICastleSiegeResultPersistencePlugIn
{
    /// <summary>Persists a scheduled result. A failure leaves the native transition pending.</summary>
    /// <param name="gameContext">The owning game context.</param>
    /// <param name="endUtc">The native scheduled end time.</param>
    /// <param name="winner">The native winner, if any.</param>
    ValueTask PersistResultAsync(IGameContext gameContext, DateTime endUtc, Guid? winner);
}
