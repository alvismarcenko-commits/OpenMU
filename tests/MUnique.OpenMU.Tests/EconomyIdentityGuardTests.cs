// <copyright file="EconomyIdentityGuardTests.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Tests;

using Microsoft.Extensions.Logging.Abstractions;
using MUnique.OpenMU.DataModel.Entities;
using MUnique.OpenMU.GameLogic;
using MUnique.OpenMU.GameLogic.Bots;
using MUnique.OpenMU.GameLogic.PlayerShopCurrencies;
using MUnique.OpenMU.Persistence;
using System.Threading;
using Moq;

/// <summary>Checks local balance and account identity boundaries.</summary>
[TestFixture]
public class EconomyIdentityGuardTests
{
    /// <summary>Rejects invalid storage debits without writing the balance.</summary>
    [TestCase(-1)]
    [TestCase(int.MinValue)]
    [TestCase(int.MaxValue)]
    public void StorageRejectsInvalidDebit(int amount)
    {
        var storage = new Storage(8, new MUnique.OpenMU.Persistence.BasicModel.ItemStorage { Money = 100 });
        Assert.That(storage.TryRemoveMoney(amount), Is.False);
        Assert.That(storage.ItemStorage.Money, Is.EqualTo(100));
        Assert.That(storage.TryRemoveMoney(100), Is.True);
        Assert.That(storage.ItemStorage.Money, Is.Zero);
    }

    /// <summary>Rejects invalid inventory debits and credit overflow.</summary>
    [Test]
    public async Task InventoryRejectsInvalidAmounts()
    {
        using var player = await PlayerTestHelper.CreatePlayerAsync().ConfigureAwait(false);
        player.Money = 100;
        var inventory = player.SelectedCharacter!.Inventory!;
        var items = inventory.Items.ToArray();
        Assert.That(player.TryRemoveMoney(-1), Is.False);
        Assert.That(player.TryRemoveMoney(int.MinValue), Is.False);
        Assert.That(player.TryRemoveMoney(int.MaxValue), Is.False);
        Assert.That(player.TryAddMoney(int.MaxValue), Is.False);
        Assert.That(player.Money, Is.EqualTo(100));
        Assert.That(inventory.Items, Is.EqualTo(items));
        Assert.That(player.TryRemoveMoney(0), Is.True);
        Assert.That(player.TryRemoveMoney(100), Is.True);
        Assert.That(player.Money, Is.Zero);
    }

    /// <summary>Invalid or overflowing Zen payments leave both balances unchanged.</summary>
    [Test]
    public async Task ShopRejectsUnsafeZenPayment()
    {
        using var buyer = await PlayerTestHelper.CreatePlayerAsync().ConfigureAwait(false);
        using var seller = await PlayerTestHelper.CreatePlayerAsync().ConfigureAwait(false);
        buyer.GameContext.Configuration.MaximumInventoryMoney = int.MaxValue;
        seller.GameContext.Configuration.MaximumInventoryMoney = int.MaxValue;
        buyer.Money = 100;
        seller.Money = int.MaxValue;
        var exchange = new ZenShopCurrencyExchange();
        foreach (var amount in new[] { -1, int.MinValue, int.MaxValue, 1 })
        {
            var price = new ShopPrice(amount);
            var result = await exchange.TryPayAsync(new ShopPurchase(buyer, seller, price, buyer.PersistenceContext)).ConfigureAwait(false);
            Assert.That(result, Is.EqualTo(amount == 1 ? ShopPaymentResult.SellerOverflow : ShopPaymentResult.LackOfCurrency));
            Assert.That(buyer.Money, Is.EqualTo(100));
            Assert.That(seller.Money, Is.EqualTo(int.MaxValue));
        }

        seller.Money = 0;
        Assert.That(await exchange.TryPayAsync(new ShopPurchase(buyer, seller, new ShopPrice(100), buyer.PersistenceContext)).ConfigureAwait(false), Is.EqualTo(ShopPaymentResult.Success));
        Assert.That(buyer.Money, Is.Zero);
        Assert.That(seller.Money, Is.EqualTo(100));
    }

    /// <summary>A login reloaded as a different identity cannot be purged.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void PurgeRejectsIdentityReplacement(bool replacementIsBot)
    {
        var context = new Mock<IPlayerContext>(MockBehavior.Strict);
        var provider = new Mock<IPersistenceContextProvider>();
        var game = new Mock<IGameContext>();
        game.SetupGet(g => g.PersistenceContextProvider).Returns(provider.Object);
        provider.Setup(p => p.CreateNewPlayerContext(game.Object.Configuration)).Returns(context.Object);
        var listed = new MUnique.OpenMU.Persistence.BasicModel.Account { Id = Guid.NewGuid(), LoginName = "guard-bot", IsBot = true };
        var replacement = new MUnique.OpenMU.Persistence.BasicModel.Account { Id = Guid.NewGuid(), LoginName = listed.LoginName, IsBot = replacementIsBot };
        context.Setup(c => c.GetAccountsOrderedByLoginNameAsync(0, 100, It.IsAny<CancellationToken>())).ReturnsAsync(new[] { listed });
        context.Setup(c => c.GetAccountsOrderedByLoginNameAsync(1, 100, It.IsAny<CancellationToken>())).ReturnsAsync(Array.Empty<Account>());
        context.Setup(c => c.GetAccountByLoginNameAsync(listed.LoginName, It.IsAny<CancellationToken>())).ReturnsAsync(replacement);
        context.Setup(c => c.Detach(replacement)).Returns(true);
        context.Setup(c => c.Dispose());
        var generator = new BotGenerator(game.Object, NullLogger.Instance);
        Assert.ThrowsAsync<InvalidOperationException>(async () => await generator.DeleteAllBotsAsync().ConfigureAwait(false));
        context.Verify(c => c.Detach(replacement), Times.Once);
        context.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>A regular account can never enter native bot initialization.</summary>
    [Test]
    public async Task BotRejectsHumanAccount()
    {
        var gameContext = GameContextTestHelper.CreateGameContext();
        using var context = gameContext.PersistenceContextProvider.CreateNewPlayerContext(gameContext.Configuration);
        var account = context.CreateNew<Account>();
        account.LoginName = "guard-human";
        var character = context.CreateNew<Character>();
        character.Name = "GuardHuman";
        account.Characters.Add(character);
        await context.SaveChangesAsync().ConfigureAwait(false);
        Assert.That(await context.GetAccountByLoginNameAsync(account.LoginName).ConfigureAwait(false), Is.Not.Null);
        var manager = new BotManager();
        Assert.That(await manager.SpawnBotAsync(gameContext, account.LoginName).ConfigureAwait(false), Is.False);
        Assert.That(manager.BotCount, Is.Zero);
        await using var bot = new BotPlayer(gameContext);
        Assert.That(await bot.InitializeAsync(account.LoginName, character.Name, account.GetId()).ConfigureAwait(false), Is.False);
        Assert.That(bot.Account, Is.Null);
    }
}
