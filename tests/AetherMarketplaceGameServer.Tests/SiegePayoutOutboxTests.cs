// <copyright file="SiegePayoutOutboxTests.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace AetherMarketplaceGameServer.Tests;

using System.IO;

[TestFixture]
public sealed class SiegePayoutOutboxTests
{
    [TestCase("origin", "evolution", false)]
    [TestCase(null, null, false)]
    [TestCase("origin", "origin", true)]
    public void SettlementDatabaseIdentityMustMatch(string? native, string? settlement, bool expected)
    {
        Assert.That(NativeSiegeAlphaPayoutPlugIn.MatchesSettlementDatabase(native, settlement), Is.EqualTo(expected));
    }

    [Test]
    public async Task ReopensPendingPayoutAfterSettlementFailureAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"siege-outbox-{Guid.NewGuid():N}");
        using var firstGate = new SemaphoreSlim(1);
        using var restartedGate = new SemaphoreSlim(1);
        try
        {
            var first = new SiegePayoutOutbox(path, firstGate);
            var pending = new SiegePayoutOutbox.PendingPayout(100, Guid.NewGuid(), Guid.NewGuid());
            await first.EnqueueAsync(pending).ConfigureAwait(false);
            await first.EnqueueAsync(pending).ConfigureAwait(false);
            Assert.That(Directory.GetFiles(path), Has.Length.EqualTo(1));
            Assert.ThrowsAsync<IOException>(() => first.DrainAsync(_ => Task.FromException(new IOException("Settlement interrupted."))));
            Assert.That(Directory.GetFiles(path), Has.Length.EqualTo(1));

            var restored = new SiegePayoutOutbox(path, restartedGate);
            SiegePayoutOutbox.PendingPayout? replay = null;
            await restored.DrainAsync(result =>
            {
                replay = result;
                return Task.CompletedTask;
            }).ConfigureAwait(false);

            Assert.That(replay, Is.EqualTo(pending));
            Assert.That(Directory.GetFiles(path), Is.Empty);
        }
        finally
        {
            Directory.Delete(path, recursive: true);
        }
    }

    [Test]
    public async Task OlderSiegeIsRetriedFirstAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"siege-outbox-{Guid.NewGuid():N}");
        using var gate = new SemaphoreSlim(1);
        try
        {
            var queue = new SiegePayoutOutbox(path, gate);
            var old = new SiegePayoutOutbox.PendingPayout(9, Guid.NewGuid(), null);
            var recent = new SiegePayoutOutbox.PendingPayout(10, Guid.NewGuid(), Guid.NewGuid());
            await queue.EnqueueAsync(recent).ConfigureAwait(false);
            await queue.EnqueueAsync(old).ConfigureAwait(false);
            Assert.ThrowsAsync<IOException>(() => queue.EnqueueAsync(old with { Winner = Guid.NewGuid() }));

            var order = new List<Guid>();
            Task Handle(SiegePayoutOutbox.PendingPayout result)
            {
                order.Add(result.Cycle);
                return Task.CompletedTask;
            }

            await queue.DrainAsync(Handle).ConfigureAwait(false);
            await queue.DrainAsync(Handle).ConfigureAwait(false);
            Assert.That(order, Is.EqualTo(new[] { old.Cycle, recent.Cycle }));
        }
        finally
        {
            Directory.Delete(path, recursive: true);
        }
    }

    [Test]
    public async Task RecreatesQueueAfterProcessStopsBeforeEnqueueAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"siege-witness-{Guid.NewGuid():N}");
        using var firstGate = new SemaphoreSlim(1);
        using var restartedGate = new SemaphoreSlim(1);
        try
        {
            var pending = new SiegePayoutOutbox.PendingPayout(100, Guid.NewGuid(), Guid.NewGuid());
            await new SiegePayoutOutbox(path, firstGate).RecordResultAsync(pending).ConfigureAwait(false);
            Assert.That(File.Exists(Path.Combine(path, pending.FileName)), Is.False);

            var reopened = new SiegePayoutOutbox(path, restartedGate);
            await reopened.RecoverResultsAsync().ConfigureAwait(false);
            await reopened.RecoverResultsAsync().ConfigureAwait(false);

            var settled = new List<SiegePayoutOutbox.PendingPayout>();
            await reopened.DrainAsync(result =>
            {
                settled.Add(result);
                return Task.CompletedTask;
            }).ConfigureAwait(false);

            Assert.That(settled, Is.EqualTo(new[] { pending }));
            Assert.That(Directory.GetFiles(path), Is.Empty);
        }
        finally
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
