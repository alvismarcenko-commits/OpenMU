// <copyright file="PlayerContext.PaidLetter.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Persistence.EntityFramework;

using System.Threading;
using Microsoft.EntityFrameworkCore;
using MUnique.OpenMU.Persistence.EntityFramework.Model;

internal partial class PlayerContext : IAtomicLetterContext
{
    /// <inheritdoc />
    public async ValueTask<bool> SavePaidLetterAsync(IPlayerContext staging, DataModel.Entities.ItemStorage inventory, int fee, CancellationToken cancellationToken = default)
    {
        if (staging is not PlayerContext source || ReferenceEquals(source, this))
        {
            throw new InvalidOperationException("A separate EF letter staging context is required.");
        }

        using var gate = await this.LockAsync(cancellationToken).ConfigureAwait(false);
        this.ValidateSave();
        var storage = this.Context.Entry(inventory);
        if (storage.State is EntityState.Detached or EntityState.Added or EntityState.Deleted || this.Context.Database.CurrentTransaction is not null)
        {
            throw new InvalidOperationException("Paid letter requires a persisted sender inventory and an independent save.");
        }

        var balance = inventory.Money;
        if (fee < 0 || balance < fee)
        {
            return false;
        }

        var entries = source.Context.ChangeTracker.Entries().Where(entry => entry.State == EntityState.Added).Select(entry => entry.Entity).ToArray();
        if (entries.OfType<LetterHeader>().Count() != 1 || entries.OfType<LetterBody>().Count() != 1)
        {
            throw new InvalidOperationException("A single prepared letter is required.");
        }

        try
        {
            foreach (var entity in entries)
            {
                this.Context.Entry(entity).State = EntityState.Added;
            }

            inventory.Money = balance - fee;
            await this.Context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch
        {
            foreach (var entity in entries)
            {
                this.Context.Entry(entity).State = EntityState.Detached;
            }

            inventory.Money = balance;
            throw;
        }
    }
}
