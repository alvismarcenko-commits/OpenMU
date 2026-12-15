// <copyright file="NativeDuelLifecycleTests.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Tests;

using System.Threading;
using MUnique.OpenMU.DataModel.Configuration;
using MUnique.OpenMU.GameLogic;
using MUnique.OpenMU.GameLogic.PlayerActions.Duel;

/// <summary>Exercises the native Duel lifecycle with synthetic in-process players.</summary>
[TestFixture]
public class NativeDuelLifecycleTests
{
    /// <summary>A declined payment releases the room; a paid duplicate response starts one duel.</summary>
    [Test]
    public async Task PaidDuelRunsAndReleasesRoomAsync()
    {
        var context = (GameContext)GameContextTestHelper.CreateGameContext();
        using var first = await PlayerTestHelper.CreatePlayerAsync(context).ConfigureAwait(false);
        using var second = await PlayerTestHelper.CreatePlayerAsync(context).ConfigureAwait(false);
        var map = first.CurrentMap!.Definition;
        var gate = new ExitGate { Map = map, X1 = 10, X2 = 10, Y1 = 10, Y2 = 10 };
        var configuration = new MUnique.OpenMU.Persistence.BasicModel.DuelConfiguration { EntranceFee = 50, MaximumScore = 1 };
        ((DuelConfiguration)configuration).DuelAreas.Add(new MUnique.OpenMU.Persistence.BasicModel.DuelArea { FirstPlayerGate = gate, SecondPlayerGate = gate });
        context.Configuration.DuelConfiguration = configuration;
        context.DuelRoomManager = new DuelRoomManager(configuration);
        var action = new DuelActions();
        first.Money = 100;
        second.Money = 100;

        await action.HandleDuelRequestAsync(first, second).ConfigureAwait(false);
        Assert.That(second.DuelRoom, Is.Not.Null);
        second.Money = 49;
        await action.HandleDuelResponseAsync(second, first, true).ConfigureAwait(false);
        Assert.That((first.Money, second.Money), Is.EqualTo((100, 49)));
        Assert.That(context.DuelRoomManager.GetRoomByIndex(0), Is.Null);

        second.Money = 100;
        await action.HandleDuelRequestAsync(first, second).ConfigureAwait(false);
        await using var room = second.DuelRoom ?? throw new InvalidOperationException("The duel invitation was not created.");
        await Task.WhenAll(
            action.HandleDuelResponseAsync(second, first, true).AsTask(),
            action.HandleDuelResponseAsync(second, first, true).AsTask()).ConfigureAwait(false);

        Assert.That((first.Money, second.Money), Is.EqualTo((50, 50)));
        await first.ClientReadyAfterMapChangeAsync().ConfigureAwait(false);
        await second.ClientReadyAfterMapChangeAsync().ConfigureAwait(false);
        Assert.That(first.CurrentMap?.Definition, Is.SameAs(map));
        Assert.That(second.CurrentMap?.Definition, Is.SameAs(map));
        await WaitUntilAsync(() => room.State == DuelState.DuelStarted).ConfigureAwait(false);
        await new UpdateDuelScorePlugIn().AttackableGotKilledAsync(second, first).ConfigureAwait(false);
        await WaitUntilAsync(() => context.DuelRoomManager.GetRoomByIndex(0) is null).ConfigureAwait(false);
        Assert.That(room.State, Is.EqualTo(DuelState.DuelFinished));
        Assert.That((first.Money, second.Money), Is.EqualTo((50, 50)));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition())
        {
            await Task.Delay(50, timeout.Token).ConfigureAwait(false);
        }
    }
}
