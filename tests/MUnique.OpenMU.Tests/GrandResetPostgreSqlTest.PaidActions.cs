// <copyright file="GrandResetPostgreSqlTest.PaidActions.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Tests;

using Microsoft.EntityFrameworkCore;
using MUnique.OpenMU.Persistence;
using MUnique.OpenMU.Persistence.EntityFramework.Model;

/// <summary>Exercises paid letter and protected account persistence against the isolated database.</summary>
public partial class GrandResetPostgreSqlTest
{
    /// <summary>A PostgreSQL rejection of the letter rolls back the fee and allows a later valid send.</summary>
    [Test]
    public async Task PaidLetterRollsBackOnInsertRejectionAsync()
    {
        var senderId = await this.SeedAsync(0).ConfigureAwait(false);
        var receiverId = await this.SeedAsync(0).ConfigureAwait(false);
        var constraint = "ek035_" + Guid.NewGuid().ToString("N");
        await using var context = this.CreateContext();
        var sender = await LoadAsync(context, senderId).ConfigureAwait(false);
        sender.RawInventory.Money = 100;
        await context.SaveChangesAsync().ConfigureAwait(false);
        await context.Database.ExecuteSqlRawAsync("""ALTER TABLE data."LetterHeader" ADD CONSTRAINT ek035_paid_letter_guard_v3 CHECK ("Subject" <> 'ek035-reject-v3')""").ConfigureAwait(false);

        try
        {
            using var persistence = CreatePersistence(context);
            var atomic = (IAtomicLetterContext)persistence;
            await using var first = this.CreateContext();
            using var rejected = CreatePersistence(first);
            var rejectedHeader = PrepareLetter(rejected, receiverId, "ek035-reject-v3");
            Assert.ThrowsAsync<DbUpdateException>(async () =>
                await atomic.SavePaidLetterAsync(rejected, sender.RawInventory, 60).ConfigureAwait(false));

            await using (var verify = this.CreateContext())
            {
                Assert.That((await LoadAsync(verify, senderId).ConfigureAwait(false)).RawInventory.Money, Is.EqualTo(100));
                Assert.That(await verify.Set<LetterHeader>().AnyAsync(letter => letter.Id == rejectedHeader.Id).ConfigureAwait(false), Is.False);
                Assert.That(await verify.Set<LetterBody>().AnyAsync(body => body.HeaderId == rejectedHeader.Id).ConfigureAwait(false), Is.False);
            }

            await using var second = this.CreateContext();
            using var accepted = CreatePersistence(second);
            var acceptedHeader = PrepareLetter(accepted, receiverId, "ek035-accept");
            Assert.That(await atomic.SavePaidLetterAsync(accepted, sender.RawInventory, 60).ConfigureAwait(false), Is.True);

            await using var third = this.CreateContext();
            using var replay = CreatePersistence(third);
            var replayHeader = PrepareLetter(replay, receiverId, "ek035-again");
            Assert.That(await atomic.SavePaidLetterAsync(replay, sender.RawInventory, 60).ConfigureAwait(false), Is.False);

            await using var stored = this.CreateContext();
            Assert.That((await LoadAsync(stored, senderId).ConfigureAwait(false)).RawInventory.Money, Is.EqualTo(40));
            Assert.That(await stored.Set<LetterHeader>().AnyAsync(letter => letter.Id == acceptedHeader.Id).ConfigureAwait(false), Is.True);
            Assert.That(await stored.Set<LetterBody>().AnyAsync(body => body.HeaderId == acceptedHeader.Id).ConfigureAwait(false), Is.True);
            Assert.That(await stored.Set<LetterHeader>().AnyAsync(letter => letter.Id == replayHeader.Id).ConfigureAwait(false), Is.False);
        }
        finally
        {
            await using var cleanup = this.CreateContext();
            await cleanup.Database.ExecuteSqlRawAsync("""ALTER TABLE data."LetterHeader" DROP CONSTRAINT ek035_paid_letter_guard_v3""").ConfigureAwait(false);
        }
    }

    /// <summary>The same persistent operation key cannot create a second debit with sufficient Zen.</summary>
    [Test]
    public async Task PaidLetterOperationKeyRejectsSecondDebitAsync()
    {
        var senderId = await this.SeedAsync(0).ConfigureAwait(false);
        var receiverId = await this.SeedAsync(0).ConfigureAwait(false);
        var operationId = Guid.NewGuid();
        var nextOperationId = Guid.NewGuid();
        await using var context = this.CreateContext();
        var sender = await LoadAsync(context, senderId).ConfigureAwait(false);
        sender.RawInventory.Money = 240;
        await context.SaveChangesAsync().ConfigureAwait(false);

        using var persistence = CreatePersistence(context);
        var atomic = (IAtomicLetterContext)persistence;
        await using var acceptedContext = this.CreateContext();
        using var accepted = CreatePersistence(acceptedContext);
        PrepareLetter(accepted, receiverId, "operation-key", operationId);
        Assert.That(await atomic.SavePaidLetterAsync(accepted, sender.RawInventory, 60).ConfigureAwait(false), Is.True);

        await using var retryContext = this.CreateContext();
        var retrySender = await LoadAsync(retryContext, senderId).ConfigureAwait(false);
        using var retryPersistence = CreatePersistence(retryContext);
        var retryAtomic = (IAtomicLetterContext)retryPersistence;
        await using var duplicateContext = this.CreateContext();
        using var duplicate = CreatePersistence(duplicateContext);
        PrepareLetter(duplicate, receiverId, "operation-key", operationId);
        Assert.ThrowsAsync<DbUpdateException>(async () =>
            await retryAtomic.SavePaidLetterAsync(duplicate, retrySender.RawInventory, 60).ConfigureAwait(false));
        Assert.That(retrySender.RawInventory.Money, Is.EqualTo(180));

        await using var nextContext = this.CreateContext();
        using var next = CreatePersistence(nextContext);
        PrepareLetter(next, receiverId, "operation-key", nextOperationId);
        Assert.That(await atomic.SavePaidLetterAsync(next, sender.RawInventory, 60).ConfigureAwait(false), Is.True);

        await using var stored = this.CreateContext();
        Assert.That((await LoadAsync(stored, senderId).ConfigureAwait(false)).RawInventory.Money, Is.EqualTo(120));
        Assert.That(await stored.Set<LetterBody>().CountAsync(body => body.HeaderId == operationId || body.HeaderId == nextOperationId).ConfigureAwait(false), Is.EqualTo(2));
    }

    /// <summary>Serializable deletion rejects an identity changed in another transaction.</summary>
    [Test]
    public async Task StaleBotDeletePreservesHumanAccountAsync()
    {
        var id = Guid.NewGuid();
        await using (var seed = this.CreateContext())
        {
            seed.Add(new Account { Id = id, LoginName = "b" + id.ToString("N")[..9], IsBot = true });
            await seed.SaveChangesAsync().ConfigureAwait(false);
        }

        await using var deleting = this.CreateContext();
        using var persistence = CreatePersistence(deleting);
        await ((IConfigurationEditContext)persistence).BeginConfigurationEditAsync(default).ConfigureAwait(false);
        var candidate = await deleting.Set<Account>().SingleAsync(account => account.Id == id).ConfigureAwait(false);
        Assert.That(candidate.IsBot, Is.True);

        await using (var changed = this.CreateContext())
        {
            var account = await changed.Set<Account>().SingleAsync(existing => existing.Id == id).ConfigureAwait(false);
            account.IsBot = false;
            await changed.SaveChangesAsync().ConfigureAwait(false);
        }

        Assert.That(await persistence.DeleteAsync(candidate).ConfigureAwait(false), Is.True);
        Assert.ThrowsAsync<PersistenceConflictException>(async () => await persistence.SaveChangesAsync().ConfigureAwait(false));

        await using var verify = this.CreateContext();
        var protectedAccount = await verify.Set<Account>().SingleAsync(account => account.Id == id).ConfigureAwait(false);
        Assert.That(protectedAccount.IsBot, Is.False);
        TestContext.Progress.WriteLine("Protected account remains present with IsBot=false after stale deletion was rejected.");
    }


    private static LetterHeader PrepareLetter(IPlayerContext staging, Guid receiverId, string subject, Guid? operationId = null)
    {
        var header = operationId is { } id
            ? (LetterHeader)staging.CreateNewWithId(typeof(Interfaces.LetterHeader), id)
            : (LetterHeader)staging.CreateNew<Interfaces.LetterHeader>();
        header.ReceiverId = receiverId;
        header.SenderName = "synthetic";
        header.ReceiverName = "synthetic";
        header.Subject = subject;
        header.LetterDate = DateTime.UtcNow;
        var body = staging.CreateNew<DataModel.Entities.LetterBody>();
        body.Header = header;
        body.Message = "fixture";
        return header;
    }
}
