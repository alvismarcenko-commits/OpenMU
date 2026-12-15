// <copyright file="IAtomicLetterContext.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Persistence;

using System.Threading;
using MUnique.OpenMU.DataModel.Entities;

/// <summary>Persists a prepared letter together with the sender's inventory debit.</summary>
public interface IAtomicLetterContext
{
    /// <summary>Commits the fee and the new letter as one save.</summary>
    /// <param name="staging">The context containing the prepared unsaved letter.</param>
    /// <param name="inventory">The sender's tracked inventory.</param>
    /// <param name="fee">The nonnegative fee in Zen.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Whether the fee and letter were saved.</returns>
    ValueTask<bool> SavePaidLetterAsync(IPlayerContext staging, ItemStorage inventory, int fee, CancellationToken cancellationToken = default);
}
