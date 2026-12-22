// <copyright file="EconomyHandlerIntegrationTests.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Tests;

using System.Threading;
using Moq;
using MUnique.OpenMU.DataModel.Configuration;
using MUnique.OpenMU.GameLogic;
using MUnique.OpenMU.GameLogic.Views;
using MUnique.OpenMU.GameLogic.Views.Duel;
using MUnique.OpenMU.GameLogic.Views.Messenger;
using MUnique.OpenMU.GameServer.MessageHandler.Duel;
using MUnique.OpenMU.GameServer.MessageHandler.Messenger;
using MUnique.OpenMU.Interfaces;
using MUnique.OpenMU.Network.Packets.ClientToServer;
using MUnique.OpenMU.Persistence.InMemory;

/// <summary>
/// Tests the GameServer message handlers using synthetic players and in-memory persistence.
/// </summary>
[TestFixture]
public class EconomyHandlerIntegrationTests
{
    private const string LetterText = "Synthetic integration test";

    /// <summary>A repeated letter request is acknowledged once per submission and stored once per operation.</summary>
    [Test]
    public async Task LetterHandlerChargesAndStoresOncePerOperationAsync()
    {
        var persistence = new InMemoryPersistenceContextProvider();
        using var sender = await PlayerTestHelper.CreatePlayerAsync(persistence).ConfigureAwait(false);
        sender.SelectedCharacter!.Name = "TestSender";
        sender.GameContext.Configuration.LetterSendPrice = 60;
        sender.Money = 240;

        var handler = new LetterSendHandlerPlugIn();
        var firstLetter = CreateLetter(51, "First letter");
        await handler.HandlePacketAsync(sender, firstLetter).ConfigureAwait(false);
        using var mailbox = persistence.CreateNewPlayerContext(sender.GameContext.Configuration);
        var firstDelivery = (await mailbox.GetAsync<LetterHeader>().ConfigureAwait(false)).Single();
        var firstBody = await mailbox.GetLetterBodyByHeaderIdAsync(firstDelivery.Id).ConfigureAwait(false);
        Assert.That(firstBody?.Message, Is.EqualTo(LetterText));
        Assert.That(sender.Money, Is.EqualTo(180));

        await handler.HandlePacketAsync(sender, firstLetter).ConfigureAwait(false);
        Assert.That(sender.Money, Is.EqualTo(180));
        Assert.That((await mailbox.GetAsync<LetterHeader>().ConfigureAwait(false)).Select(letter => letter.Id), Is.EqualTo(new[] { firstDelivery.Id }));

        await handler.HandlePacketAsync(sender, CreateLetter(52, "Second letter")).ConfigureAwait(false);
        var letters = (await mailbox.GetAsync<LetterHeader>().ConfigureAwait(false)).ToArray();
        Assert.That(letters.Select(letter => (letter.ReceiverName, letter.Subject)), Is.EquivalentTo(new[]
        {
            ("Recipient", "First letter"),
            ("Recipient", "Second letter"),
        }));
        Assert.That(sender.Money, Is.EqualTo(120));
        var replies = GetViewMock<ILetterSendResultPlugIn>(sender);
        replies.Verify(view => view.LetterSendResultAsync(LetterSendSuccess.Success, 51), Times.Exactly(2));
        replies.Verify(view => view.LetterSendResultAsync(LetterSendSuccess.Success, 52), Times.Once);
        TestContext.WriteLine("Letter balance: 240 -> 180 -> 180 -> 120 Zen; mailbox count: 0 -> 1 -> 1 -> 2.");
    }

    /// <summary>A Duel response charges both players once or declines without charging either player.</summary>
    /// <param name="opponentBalance">The balance of the player accepting the invitation.</param>
    [TestCase(40)]
    [TestCase(150)]
    public async Task DuelHandlersApplyOneResultAsync(int opponentBalance)
    {
        var context = (GameContext)GameContextTestHelper.CreateGameContext();
        using var requester = await PlayerTestHelper.CreatePlayerAsync(context).ConfigureAwait(false);
        using var opponent = await PlayerTestHelper.CreatePlayerAsync(context).ConfigureAwait(false);
        requester.SelectedCharacter!.Name = "Requester";
        opponent.SelectedCharacter!.Name = "Opponent";
        requester.Money = 150;
        opponent.Money = 150;
        await requester.AddObserverAsync(opponent).ConfigureAwait(false);
        await opponent.AddObserverAsync(requester).ConfigureAwait(false);

        var arena = new MUnique.OpenMU.Persistence.BasicModel.GameMapDefinition
        {
            Number = 1,
            IsActive = true,
            TerrainData = new byte[ushort.MaxValue + 3],
        };
        context.Configuration.Maps.Add(arena);
        var gate = new ExitGate { Map = arena, X1 = 10, X2 = 10, Y1 = 10, Y2 = 10 };
        var rules = new MUnique.OpenMU.Persistence.BasicModel.DuelConfiguration { EntranceFee = 50, MaximumScore = 1 };
        ((DuelConfiguration)rules).DuelAreas.Add(new MUnique.OpenMU.Persistence.BasicModel.DuelArea { FirstPlayerGate = gate, SecondPlayerGate = gate });
        context.Configuration.DuelConfiguration = rules;
        context.DuelRoomManager = new DuelRoomManager(rules);

        var request = new DuelStartRequest(new byte[DuelStartRequest.Length]) { PlayerId = opponent.Id, PlayerName = opponent.Name };
        await new DuelStartRequestHandlerPlugIn().HandlePacketAsync(requester, request).ConfigureAwait(false);
        await using var room = opponent.DuelRoom ?? throw new InvalidOperationException("The handler did not create an invitation.");
        Assert.That(room.State, Is.EqualTo(DuelState.DuelRequested));

        opponent.Money = opponentBalance;
        var response = new DuelStartResponse(new byte[DuelStartResponse.Length]) { PlayerId = requester.Id, PlayerName = requester.Name, Response = true };
        var handler = new DuelStartResponseHandlerPlugIn();
        await handler.HandlePacketAsync(opponent, response).ConfigureAwait(false);
        var requesterView = GetViewMock<IShowDuelRequestResultPlugIn>(requester);
        var requesterStart = GetViewMock<IInitializeDuelPlugIn>(requester);

        if (opponentBalance < rules.EntranceFee)
        {
            Assert.That(await opponent.GetObservingPlayerWithIdAsync(requester.Id).ConfigureAwait(false), Is.SameAs(requester));
            await handler.HandlePacketAsync(opponent, response).ConfigureAwait(false);
            Assert.That((requester.Money, opponent.Money), Is.EqualTo((150, opponentBalance)));
            Assert.That(context.DuelRoomManager.GetRoomByIndex(0), Is.Null);
            Assert.That(room.State, Is.EqualTo(DuelState.DuelStartFailed));
            GetViewMock<IShowDuelRequestResultPlugIn>(opponent).Verify(view => view.ShowDuelRequestResultAsync(DuelStartResult.FailedByNotEnoughMoney, requester), Times.Once);
            requesterStart.Verify(view => view.InitializeDuelAsync(It.IsAny<DuelRoom>()), Times.Never);
            TestContext.WriteLine("Duel declined: 150/40 Zen unchanged; zero room starts.");
            return;
        }

        Assert.That((requester.Money, opponent.Money), Is.EqualTo((100, 100)));
        await requester.ClientReadyAfterMapChangeAsync().ConfigureAwait(false);
        await opponent.ClientReadyAfterMapChangeAsync().ConfigureAwait(false);
        Assert.That(requester.CurrentMap?.Definition, Is.SameAs(arena));
        Assert.That(opponent.CurrentMap?.Definition, Is.SameAs(arena));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (room.State != DuelState.DuelStarted)
        {
            await Task.Delay(50, timeout.Token).ConfigureAwait(false);
        }

        Assert.That(await opponent.GetObservingPlayerWithIdAsync(response.PlayerId).ConfigureAwait(false), Is.SameAs(requester));
        await handler.HandlePacketAsync(opponent, response).ConfigureAwait(false);
        Assert.That((requester.Money, opponent.Money), Is.EqualTo((100, 100)));
        Assert.That(context.DuelRoomManager.GetRoomByIndex(0), Is.SameAs(room));
        requesterView.Verify(view => view.ShowDuelRequestResultAsync(DuelStartResult.Success, opponent), Times.Once);
        requesterStart.Verify(view => view.InitializeDuelAsync(room), Times.Once);
        GetViewMock<IInitializeDuelPlugIn>(opponent).Verify(view => view.InitializeDuelAsync(room), Times.Once);
        TestContext.WriteLine("Duel accepted: 150/150 -> 100/100 Zen, then unchanged; one room start.");
    }

    private static LetterSendRequest CreateLetter(uint operationId, string subject)
    {
        return new LetterSendRequest(new byte[LetterSendRequest.GetRequiredSize(LetterText)])
        {
            LetterId = operationId,
            Receiver = "Recipient",
            Title = subject,
            MessageLength = (ushort)LetterText.Length,
            Message = LetterText,
        };
    }

    private static Mock<T> GetViewMock<T>(Player player)
        where T : class, IViewPlugIn
        => Mock.Get(player.ViewPlugIns.GetPlugIn<T>() ?? throw new InvalidOperationException("The synthetic view is missing."));
}
