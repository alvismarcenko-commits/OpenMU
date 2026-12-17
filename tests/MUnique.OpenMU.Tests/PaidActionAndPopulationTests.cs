// <copyright file="PaidActionAndPopulationTests.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Tests;

using MUnique.OpenMU.DataModel.Configuration;
using MUnique.OpenMU.GameLogic;
using MUnique.OpenMU.GameLogic.Bots;
using MUnique.OpenMU.GameLogic.Offline;
using MUnique.OpenMU.GameLogic.PlayerActions.Messenger;
using MUnique.OpenMU.Interfaces;

/// <summary>Exercises paid actions and local session classification without a database.</summary>
[TestFixture]
public class PaidActionAndPopulationTests
{
    /// <summary>Two simultaneous sends with one fee can persist only one letter.</summary>
    [Test]
    public async Task LetterRejectsTheSecondDebitAsync()
    {
        using var player = await PlayerTestHelper.CreatePlayerAsync().ConfigureAwait(false);
        player.GameContext.Configuration.LetterSendPrice = 60;
        player.Money = 100;
        var action = new LetterSendAction();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sends = Enumerable.Range(1, 2).Select(id => Task.Run(async () =>
        {
            await gate.Task.ConfigureAwait(false);
            await action.SendLetterAsync(player, "recipient", "hello", "subject", 0, 0, (uint)id).ConfigureAwait(false);
        })).ToArray();
        gate.SetResult(true);
        await Task.WhenAll(sends).ConfigureAwait(false);

        using var context = player.GameContext.PersistenceContextProvider.CreateNewPlayerContext(player.GameContext.Configuration);
        var letters = await context.GetAsync<LetterHeader>().ConfigureAwait(false);
        Assert.That(letters.Count(), Is.EqualTo(1));
        Assert.That(player.Money, Is.EqualTo(40));
    }

    /// <summary>Repeated operation IDs are charged once even when there is Zen for every send.</summary>
    [Test]
    public async Task LetterRetransmissionDoesNotChargeAgainAsync()
    {
        using var player = await PlayerTestHelper.CreatePlayerAsync().ConfigureAwait(false);
        player.GameContext.Configuration.LetterSendPrice = 60;
        player.Money = 240;
        var action = new LetterSendAction();
        await action.SendLetterAsync(player, "recipient", "hello", "subject", 0, 0, 51).ConfigureAwait(false);
        await action.SendLetterAsync(player, "recipient", "hello", "subject", 0, 0, 51).ConfigureAwait(false);
        Assert.That(player.Money, Is.EqualTo(180));

        await action.SendLetterAsync(player, "recipient", "hello", "subject", 0, 0, 52).ConfigureAwait(false);
        using var context = player.GameContext.PersistenceContextProvider.CreateNewPlayerContext(player.GameContext.Configuration);
        var letters = await context.GetAsync<LetterHeader>().ConfigureAwait(false);
        Assert.That(letters.Count(), Is.EqualTo(2));
        Assert.That(player.Money, Is.EqualTo(120));
    }

    /// <summary>One response owns the invitation, and paired debits do not partially charge a player.</summary>
    [Test]
    public async Task DuelResponseAndFeeAreCollectedOnceAsync()
    {
        using var first = await PlayerTestHelper.CreatePlayerAsync().ConfigureAwait(false);
        using var second = await PlayerTestHelper.CreatePlayerAsync().ConfigureAwait(false);
        await using var room = new DuelRoom(new DuelArea(), first, second) { State = DuelState.DuelRequested };
        first.Money = 100;
        second.Money = 40;
        Assert.That(PlayerMoneyExtensions.TryRemoveMoneyFromBoth(first, second, 50), Is.False);
        Assert.That(PlayerMoneyExtensions.TryRemoveMoneyFromBoth(first, second, -1), Is.False);
        Assert.That((first.Money, second.Money), Is.EqualTo((100, 40)));

        second.Money = 100;
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var responses = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            await gate.Task.ConfigureAwait(false);
            return room.TryClaimResponse() && PlayerMoneyExtensions.TryRemoveMoneyFromBoth(first, second, 50);
        })).ToArray();
        gate.SetResult(true);
        var charged = await Task.WhenAll(responses).ConfigureAwait(false);
        Assert.That(charged.Count(result => result), Is.EqualTo(1));
        Assert.That((first.Money, second.Money), Is.EqualTo((50, 50)));
    }

    /// <summary>Classification tracks entry and exit without excluding any capacity slots.</summary>
    [Test]
    public async Task PopulationSeparatesSessionsAndPreservesCapacityAsync()
    {
        var context = (GameContext)GameContextTestHelper.CreateGameContext();
        await using var bot = new BotPlayer(context);
        await using var offline = new OfflinePlayer(context);
        using var human = await PlayerTestHelper.CreatePlayerAsync(context).ConfigureAwait(false);
        using var waiting = new Player(context);
        var character = human.SelectedCharacter!;
        character.Name = "Population";
        await human.SetSelectedCharacterAsync(null).ConfigureAwait(false);
        await context.AddPlayerAsync(human).ConfigureAwait(false);
        await context.AddPlayerAsync(bot).ConfigureAwait(false);
        await context.AddPlayerAsync(offline).ConfigureAwait(false);
        await context.AddPlayerAsync(waiting).ConfigureAwait(false);

        Assert.That(context.Population, Is.EqualTo(new PlayerPopulation(0, 1, 1, 2)));
        await human.SetSelectedCharacterAsync(character).ConfigureAwait(false);
        Assert.That(context.Population, Is.EqualTo(new PlayerPopulation(1, 1, 1, 1)));
        Assert.That(context.Population.Connections, Is.EqualTo(context.PlayerCount).And.EqualTo(4));
        await human.SetSelectedCharacterAsync(null).ConfigureAwait(false);
        Assert.That(context.Population, Is.EqualTo(new PlayerPopulation(0, 1, 1, 2)));
        await human.SetSelectedCharacterAsync(character).ConfigureAwait(false);
        Assert.That(context.Population, Is.EqualTo(new PlayerPopulation(1, 1, 1, 1)));

        await context.RemovePlayerAsync(bot).ConfigureAwait(false);
        await context.RemovePlayerAsync(bot).ConfigureAwait(false);
        await context.RemovePlayerAsync(human).ConfigureAwait(false);
        Assert.That(context.Population, Is.EqualTo(new PlayerPopulation(0, 0, 1, 1)));
        Assert.That(context.PlayerCount, Is.EqualTo(2));
        await context.RemovePlayerAsync(waiting).ConfigureAwait(false);
        await context.RemovePlayerAsync(offline).ConfigureAwait(false);
        Assert.That(context.Population, Is.EqualTo(new PlayerPopulation(0, 0, 0)));
    }
}
