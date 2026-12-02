// Licensed under the MIT License. See LICENSE file in the project root for full license information.
namespace MUnique.OpenMU.Persistence;

using MUnique.OpenMU.DataModel.Entities;
using System.Threading;

/// <summary>Reads earned points retained by a committed Grand Reset.</summary>
public interface IRetainedResetPointsContext
{
    /// <summary>Reads the permanent earned pool without granting or spending points.</summary>
    /// <param name="character">The enrolled character.</param>
    /// <param name="realm">The prestige realm.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The retained earned pool.</returns>
    ValueTask<int> ReadRetainedResetPointsAsync(Character character, string realm, CancellationToken cancellationToken = default);
}
