// <copyright file="PlayerMoneyExtensions.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.GameLogic;

/// <summary>
/// Extensions to move money between the inventory and the vault of a <see cref="Player"/>.
/// </summary>
public static class PlayerMoneyExtensions
{
    private static readonly object InventoryZenLock = new();

    /// <summary>
    /// Tries to remove the money from the player inventory.
    /// </summary>
    /// <param name="player">The player.</param>
    /// <param name="value">The value that should be removed.</param>
    /// <returns><c>True</c>, if the player inventory had enough money to remove; Otherwise, <c>false</c>.</returns>
    public static bool TryRemoveMoney(this Player player, int value)
    {
        lock (InventoryZenLock)
        {
            var balance = player.Money;
            if (value < 0 || balance < value || (value != 0 && player.SelectedCharacter?.Inventory is null))
            {
                return false;
            }

            player.Money = balance - value;
            return true;
        }
    }

    /// <summary>Collects the same fee from both players, or leaves both balances alone.</summary>
    internal static bool TryRemoveMoneyFromBoth(Player first, Player second, int fee)
    {
        lock (InventoryZenLock)
        {
            if (ReferenceEquals(first, second) || fee < 0 || first.Money < fee || second.Money < fee
                || (fee != 0 && (first.SelectedCharacter?.Inventory is null || second.SelectedCharacter?.Inventory is null)))
            {
                return false;
            }

            first.Money -= fee;
            second.Money -= fee;
            return true;
        }
    }

    /// <summary>
    /// Tries to add the money to the player inventory.
    /// </summary>
    /// <param name="player">The player.</param>
    /// <param name="value">The value that should be added.</param>
    /// <returns><c>True</c>, if the player inventory had space to add money; Otherwise, <c>false</c>.</returns>
    public static bool TryAddMoney(this Player player, int value)
    {
        lock (InventoryZenLock)
        {
            var balance = (long)player.Money + value;
            var maximum = player.GameContext?.Configuration?.MaximumInventoryMoney ?? int.MaxValue;
            if (balance < 0 || balance > maximum)
            {
                return false;
            }

            player.Money = (int)balance;
            return true;
        }
    }

    /// <summary>
    /// Tries to deposit the money from the player inventory.
    /// </summary>
    /// <param name="player">The player.</param>
    /// <param name="value">The value that should be moved to the vault.</param>
    /// <returns><c>True</c>, if the player inventory had enough money to move; Otherwise, <c>false</c>.</returns>
    public static bool TryDepositVaultMoney(this Player player, uint value)
    {
        if (player.Vault is null || value > int.MaxValue)
        {
            return false;
        }

        // The sum is calculated as long and limited to int.MaxValue, so it can't wrap and the value fits into an int.
        var maximum = player.GameContext?.Configuration?.MaximumVaultMoney ?? int.MaxValue;
        if ((long)player.Vault.ItemStorage.Money + value > maximum)
        {
            return false;
        }

        if (player.TryRemoveMoney((int)value))
        {
            return player.Vault.TryAddMoney((int)value);
        }

        return false;
    }

    /// <summary>
    /// Tries to take the money from the vault.
    /// </summary>
    /// <param name="player">The player.</param>
    /// <param name="value">The value that should be retrieved from the vault.</param>
    /// <returns><c>True</c>, if the vault is not locked, had enough money to move and player inventory isn't maximum; Otherwise, <c>false</c>.</returns>
    public static bool TryTakeVaultMoney(this Player player, uint value)
    {
        if (player.Vault is null || player.IsVaultLocked || value > int.MaxValue)
        {
            return false;
        }

        // The sum is calculated as long and limited to int.MaxValue, so it can't wrap and the value fits into an int.
        var maximum = player.GameContext?.Configuration?.MaximumInventoryMoney ?? int.MaxValue;
        if ((long)player.Money + value > maximum)
        {
            return false;
        }

        if (player.Vault.TryRemoveMoney((int)value))
        {
            return player.TryAddMoney((int)value);
        }

        return false;
    }
}
