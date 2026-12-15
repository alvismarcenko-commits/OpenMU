// <copyright file="GrandResetPostgreSqlTest.Zen.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Tests;

using System.IO;
using Microsoft.EntityFrameworkCore;
using MUnique.OpenMU.GameLogic;

/// <summary>Exercises the inventory Zen concurrency token on the isolated account model.</summary>
public partial class GrandResetPostgreSqlTest
{
    /// <summary>Only one independent storage debit can commit; the losing inventory write is rolled back.</summary>
    [Test]
    public async Task NativeZenStorageRejectsStaleDebitAsync()
    {
        var witness = Environment.GetEnvironmentVariable("AETHER_EK034_ZEN_WITNESS");
        if (string.IsNullOrEmpty(witness))
        {
            Assert.Ignore("The isolated EK-03.4 witness path is required.");
        }

        if (Environment.GetEnvironmentVariable("AETHER_GR_RESTART_PHASE") == "verify")
        {
            var persistedId = Guid.Parse(await File.ReadAllTextAsync(witness!).ConfigureAwait(false));
            await this.AssertZenWitnessAsync(persistedId).ConfigureAwait(false);
            return;
        }

        var id = await this.SeedAsync(0).ConfigureAwait(false);
        await using (var seed = this.CreateContext())
        {
            var character = await LoadAsync(seed, id).ConfigureAwait(false);
            character.RawInventory.Money = 100;
            await seed.SaveChangesAsync().ConfigureAwait(false);
        }

        await using var winner = this.CreateContext();
        await using var stale = this.CreateContext();
        var first = await LoadAsync(winner, id).ConfigureAwait(false);
        var second = await LoadAsync(stale, id).ConfigureAwait(false);
        var debit = new Storage(8, first.RawInventory);
        Assert.That(debit.TryRemoveMoney(-1), Is.False);
        Assert.That(debit.TryRemoveMoney(int.MaxValue), Is.False);
        Assert.That(first.RawInventory.Money, Is.EqualTo(100));
        Assert.That(debit.TryRemoveMoney(60), Is.True);
        Assert.That(new Storage(8, second.RawInventory).TryRemoveMoney(60), Is.True);
        second.RawInventory.RawItems.Single(item => item.ItemSlot == 0).Level = 10;

        await winner.SaveChangesAsync().ConfigureAwait(false);
        Assert.ThrowsAsync<DbUpdateConcurrencyException>(async () => await stale.SaveChangesAsync().ConfigureAwait(false));
        await this.AssertZenWitnessAsync(id).ConfigureAwait(false);
        await File.WriteAllTextAsync(witness!, id.ToString()).ConfigureAwait(false);
    }

    private async Task AssertZenWitnessAsync(Guid id)
    {
        await using var reopened = this.CreateContext();
        var persisted = await LoadAsync(reopened, id).ConfigureAwait(false);
        Assert.That(persisted.RawInventory.Money, Is.EqualTo(40));
        Assert.That(persisted.RawInventory.RawItems.OrderBy(item => item.ItemSlot).Select(item => item.Level), Is.EqualTo(new byte[] { 9, 7 }));
        Assert.That(new Storage(8, persisted.RawInventory).TryRemoveMoney(60), Is.False);
        Assert.That(persisted.RawInventory.Money, Is.EqualTo(40));
    }
}
