// <copyright file="LetterSendAction.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.GameLogic.PlayerActions.Messenger;

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using MUnique.OpenMU.GameLogic.Views;
using MUnique.OpenMU.GameLogic.Views.Inventory;
using MUnique.OpenMU.GameLogic.Views.Messenger;
using MUnique.OpenMU.Interfaces;
using MUnique.OpenMU.Persistence;
using Nito.AsyncEx;

/// <summary>
/// Action to send a letter to another player.
/// </summary>
public class LetterSendAction
{
    private static readonly ConditionalWeakTable<Player, LetterSession> Sessions = new();

    /// <summary>
    /// Sends the letter.
    /// </summary>
    /// <param name="player">The player.</param>
    /// <param name="receiver">The receiver.</param>
    /// <param name="message">The message.</param>
    /// <param name="title">The title.</param>
    /// <param name="rotation">The rotation.</param>
    /// <param name="animation">The animation.</param>
    /// <param name="letterId">The client side letter id.</param>
    public async ValueTask SendLetterAsync(Player player, string receiver, string message, string title, byte rotation, byte animation, uint letterId)
    {
        using var loggerScope = player.Logger.BeginScope(this.GetType());
        if (player.SelectedCharacter is not { Inventory: { } inventory } character)
        {
            await player.InvokeViewPlugInAsync<ILetterSendResultPlugIn>(p => p.LetterSendResultAsync(LetterSendSuccess.TryAgain, letterId)).ConfigureAwait(false);
            return;
        }

        // The wire identifier belongs to this client session. A new login may reuse it.
        var session = Sessions.GetValue(player, static _ => new LetterSession());
        using var requestLock = await session.Gate.LockAsync().ConfigureAwait(false);
        var operation = (character.Name, letterId);
        if (session.Completed.Contains(operation))
        {
            await player.InvokeViewPlugInAsync<ILetterSendResultPlugIn>(p => p.LetterSendResultAsync(LetterSendSuccess.Success, letterId)).ConfigureAwait(false);
            return;
        }

        var sendPrice = player.GameContext.Configuration.LetterSendPrice;
        if (sendPrice < 0 || player.Money < sendPrice)
        {
            await player.ShowLocalizedBlueMessageAsync(nameof(PlayerMessage.NotEnoughMoneyToSendLetter)).ConfigureAwait(false);
            await player.InvokeViewPlugInAsync<ILetterSendResultPlugIn>(p => p.LetterSendResultAsync(LetterSendSuccess.NotEnoughMoney, letterId)).ConfigureAwait(false);
            return;
        }

        var atomic = player.PersistenceContext as IAtomicLetterContext;
        if (atomic is null && !player.TryRemoveMoney(sendPrice))
        {
            await player.InvokeViewPlugInAsync<ILetterSendResultPlugIn>(p => p.LetterSendResultAsync(LetterSendSuccess.NotEnoughMoney, letterId)).ConfigureAwait(false);
            return;
        }

        LetterHeader letter;
        var saved = false;
        try
        {
            using var context = player.GameContext.PersistenceContextProvider.CreateNewPlayerContext(player.GameContext.Configuration);
            var operationId = atomic is not null && character is Persistence.IIdentifiable persistentCharacter
                ? CreateOperationId(session.Id, persistentCharacter.Id, letterId)
                : (Guid?)null;
            letter = this.CreateLetter(context, player, receiver, message, title, rotation, animation, operationId);

            if (!await context.CanSaveLetterAsync(letter).ConfigureAwait(false))
            {
                await player.InvokeViewPlugInAsync<ILetterSendResultPlugIn>(p => p.LetterSendResultAsync(LetterSendSuccess.ReceiverNotExists, letterId)).ConfigureAwait(false);
                return;
            }

            saved = atomic is null
                ? await context.SaveChangesAsync().ConfigureAwait(false)
                : await atomic.SavePaidLetterAsync(context, inventory, sendPrice).ConfigureAwait(false);
            if (!saved && atomic is not null)
            {
                await player.InvokeViewPlugInAsync<ILetterSendResultPlugIn>(p => p.LetterSendResultAsync(LetterSendSuccess.NotEnoughMoney, letterId)).ConfigureAwait(false);
                return;
            }

            if (saved)
            {
                session.Completed.Add(operation);
            }

            if (saved && atomic is not null)
            {
                await player.InvokeViewPlugInAsync<IUpdateMoneyPlugIn>(p => p.UpdateMoneyAsync()).ConfigureAwait(false);
            }
            if (!saved)
            {
                throw new InvalidOperationException("Letter persistence reported no saved changes.");
            }
        }
        catch (Exception ex)
        {
            player.Logger.LogError(ex, "Unexpected error when trying to send a letter");
            await player.InvokeViewPlugInAsync<ILetterSendResultPlugIn>(p => p.LetterSendResultAsync(LetterSendSuccess.TryAgain, letterId)).ConfigureAwait(false);
            await player.ShowLocalizedBlueMessageAsync(nameof(PlayerMessage.ErrorDuringSendingLetter)).ConfigureAwait(false);
            return;
        }
        finally
        {
            if (atomic is null && !saved && !player.TryAddMoney(sendPrice))
            {
                player.Logger.LogError("Could not restore the Zen fee after letter persistence failed.");
            }
        }

        await player.InvokeViewPlugInAsync<ILetterSendResultPlugIn>(p => p.LetterSendResultAsync(LetterSendSuccess.Success, letterId)).ConfigureAwait(false);

        // Try to forward it to the player, if he is online
        if (player.GameContext is IGameServerContext gameServerContext)
        {
            await gameServerContext.FriendServer.ForwardLetterAsync(letter).ConfigureAwait(false);

            // E.g. the Discord bot can notify the receiver.
            await gameServerContext.EventPublisher.GameEventAsync(new LetterReceivedEvent(gameServerContext.Id, DateTime.UtcNow, letter.ReceiverName ?? receiver, letter.SenderName ?? player.Name, letter.Subject ?? string.Empty)).ConfigureAwait(false);
        }
    }

    private static Guid CreateOperationId(Guid sessionId, Guid senderId, uint letterId)
    {
        Span<byte> identity = stackalloc byte[36];
        sessionId.TryWriteBytes(identity);
        senderId.TryWriteBytes(identity[16..]);
        BinaryPrimitives.WriteUInt32LittleEndian(identity[32..], letterId);
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(identity, hash);
        return new Guid(hash[..16]);
    }

    private LetterHeader CreateLetter(IContext context, Player player, string receiver, string message, string title, byte rotation, byte animation, Guid? operationId)
    {
        var letterHeader = operationId is { } id
            ? (LetterHeader)context.CreateNewWithId(typeof(LetterHeader), id)
            : context.CreateNew<LetterHeader>();
        letterHeader.LetterDate = DateTime.UtcNow;
        letterHeader.SenderName = player.SelectedCharacter!.Name;
        letterHeader.ReceiverName = receiver;
        letterHeader.Subject = title;

        var letterBody = context.CreateNew<LetterBody>();
        letterBody.Header = letterHeader;
        letterBody.Message = message;
        letterBody.SenderAppearance = context.CreateNew<AppearanceData>();
        letterBody.SenderAppearance.CharacterClass = player.AppearanceData.CharacterClass;
        player.AppearanceData.EquippedItems.Select(i => i.MakePersistent(context, player.GameContext.Configuration)).ForEach(letterBody.SenderAppearance.EquippedItems.Add);
        letterBody.Rotation = rotation;
        letterBody.Animation = animation;
        return letterHeader;
    }

    private sealed class LetterSession
    {
        public Guid Id { get; } = Guid.NewGuid();

        public AsyncLock Gate { get; } = new();

        public HashSet<(string? Character, uint LetterId)> Completed { get; } = new();
    }
}
