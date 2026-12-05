// <copyright file="BuildPresetChatCommandPlugIn.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.GameLogic.PlugIns.ChatCommands;

using System.Data.Common;
using System.Runtime.InteropServices;
using MUnique.OpenMU.AttributeSystem;
using MUnique.OpenMU.GameLogic.Attributes;
using MUnique.OpenMU.GameLogic.Resets;
using MUnique.OpenMU.GameLogic.Views.Character;
using MUnique.OpenMU.Persistence;
using MUnique.OpenMU.PlugIns;

/// <summary>Save and apply an Ascension base stat build using the native unspent point budget.</summary>
[Guid("cd458fb9-e97f-4cb9-a4be-e615c83e11a5")]
[PlugIn]
[ChatCommandHelp(Command)]
public sealed class BuildPresetChatCommandPlugIn : IChatCommandPlugIn
{
    private const string Command = "/build";
    private const int FreeBuildSlots = 3;
    private const int PremiumAdditionalSlots = 2;
    private const int MaximumBuildSlots = FreeBuildSlots + PremiumAdditionalSlots;
    private static readonly AttributeDefinition[] Attributes = [Stats.BaseStrength, Stats.BaseAgility, Stats.BaseVitality, Stats.BaseEnergy, Stats.BaseLeadership];

    /// <inheritdoc />
    public string Key => Command;

    /// <inheritdoc />
    public CharacterStatus MinCharacterStatusRequirement => CharacterStatus.Normal;

    /// <inheritdoc />
    public async ValueTask HandleCommandAsync(Player player, string command)
    {
        var realm = player.GameContext.FeaturePlugIns.GetPlugIn<ResetFeaturePlugIn>()?.Configuration?.PrestigeRealm;
        if (Environment.GetEnvironmentVariable("AETHER_LOCAL_STAGING") != "true"
            || realm is not ("origin" or "legacy" or "evolution" or "ascension")
            || player.PersistenceContext is not IBuildPresetContext persistence)
        {
            return;
        }

        var lab = Environment.GetEnvironmentVariable("AETHER_BUILD_PRESET_LAB") == "true"
            ? persistence as ILabBuildPresetContext : null;
        if (lab is null && realm != "ascension")
        {
            return;
        }

        var args = command.Split(' ', 4, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var slots = lab is null ? FreeBuildSlots : MaximumBuildSlots;
        var operation = args.Length > 1 ? args[1] : string.Empty;
        var slot = 0;
        var validSlot = args.Length >= 3 && int.TryParse(args[2], out slot) && slot >= 1 && slot <= slots;
        var valid = operation switch
        {
            "save" or "apply" => args.Length == 3 && validSlot,
            "list" or "respec" or "premium-checkout" => lab is not null && args.Length == 2,
            "delete" => lab is not null && args.Length == 3 && validSlot,
            "rename" => lab is not null && args.Length == 4 && validSlot
                && args[3].Length <= 24 && args[3].All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_'),
            _ => false,
        };
        if (!valid)
        {
            if (lab is not null)
            {
                await player.ShowBlueMessageAsync($"/build list | save/apply/delete <1-{slots}> | rename <slot> <name> | respec").ConfigureAwait(false);
            }
            else
            {
                await player.ShowLocalizedBlueMessageAsync("BuildPresetHelp").ConfigureAwait(false);
            }

            return;
        }

        try
        {
            await player.RunPersistenceExclusiveAsync(() => ExecuteAsync(player, persistence, lab, realm, operation, slot, slots, args.Length == 4 ? args[3] : string.Empty)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            player.Logger.LogWarning(ex, "Unable to access the selected character's build preset.");
            await player.ShowLocalizedBlueMessageAsync("BuildPresetUnavailable").ConfigureAwait(false);
        }
    }

    private static async ValueTask ExecuteAsync(Player player, IBuildPresetContext persistence, ILabBuildPresetContext? lab, string realm, string operation, int slot, int slots, string name)
    {
        if (player.SelectedCharacter is not { CharacterClass: { } characterClass } character
            || player.Attributes is not { } attributes
            || player.PlayerState.CurrentState != PlayerState.EnteredWorld
            || !player.IsAlive || !player.IsAtSafezone() || player.DuelRoom is not null
            || player.OpenedNpc is not null || player.TradingPartner is not null
            || player.TemporaryStorage is { ItemStorage.Items.Count: > 0 })
        {
            await player.ShowLocalizedBlueMessageAsync("BuildPresetUnavailable").ConfigureAwait(false);
            return;
        }

        if (lab is not null && operation == "premium-checkout")
        {
            var token = await lab.BeginBuildPremiumCheckoutAsync(character, realm).ConfigureAwait(false);
            await player.ShowBlueMessageAsync(token is null
                ? "Build Premium checkout unavailable or already active."
                : $"BP32:{token}").ConfigureAwait(false);
            return;
        }

        if (lab is not null)
        {
            var unlockedSlots = FreeBuildSlots;
            if ((operation == "list" || slot > FreeBuildSlots)
                && await lab.HasBuildPremiumAsync(character, realm).ConfigureAwait(false))
            {
                unlockedSlots += PremiumAdditionalSlots;
            }

            if (slot > unlockedSlots)
            {
                await player.ShowBlueMessageAsync("Build Premium slot is locked.").ConfigureAwait(false);
                return;
            }

            if (operation == "list")
            {
                for (var index = unlockedSlots + 1; index <= MaximumBuildSlots; index++)
                {
                    await player.ShowBlueMessageAsync($"{index}: [Premium locked]").ConfigureAwait(false);
                }

                slots = unlockedSlots;
            }
        }

        if (lab is not null && operation == "list")
        {
            for (var index = 1; index <= slots; index++)
            {
                var preset = await lab.ReadNamedBuildAsync(character, realm, index).ConfigureAwait(false);
                var description = preset is { } saved
                    ? $"{saved.Name} ({string.Join("/", saved.Targets)})"
                    : "-";
                await player.ShowBlueMessageAsync($"{index}: {description}").ConfigureAwait(false);
            }

            return;
        }

        if (lab is not null && operation is "rename" or "delete")
        {
            var changed = operation == "rename"
                ? await lab.RenameBuildAsync(character, realm, slot, name).ConfigureAwait(false)
                : await lab.DeleteBuildAsync(character, realm, slot).ConfigureAwait(false);
            await player.ShowBlueMessageAsync(changed ? "Build slot updated." : "Build slot is empty.").ConfigureAwait(false);
            return;
        }

        var minimum = new int[Attributes.Length];
        var current = new int[Attributes.Length];
        var maximum = new int[Attributes.Length];
        for (var index = 0; index < Attributes.Length; index++)
        {
            var attribute = Attributes[index];
            if (characterClass.GetStatAttribute(attribute) is not { IncreasableByPlayer: true } stat)
            {
                continue;
            }

            var value = attributes[attribute];
            // Keep preset restores inside the signed range validated by legacy stat controls.
            maximum[index] = (int)Math.Min(short.MaxValue, attribute.MaximumValue ?? short.MaxValue);
            minimum[index] = (int)stat.BaseValue;
            if (lab is not null)
            {
                maximum[index] = Math.Min(maximum[index], ReadLimit("AETHER_BUILD_LAB_STAT_CAP", short.MaxValue, 1, short.MaxValue));
            }

            if (!float.IsFinite(value) || value < 0 || value != MathF.Truncate(value) || value > maximum[index])
            {
                await player.ShowLocalizedBlueMessageAsync("BuildPresetUnavailable").ConfigureAwait(false);
                return;
            }

            current[index] = (int)value;
        }

        if (operation == "save")
        {
            if (lab is null)
            {
                await persistence.SaveBuildPresetAsync(character, slot, characterClass.Number, current).ConfigureAwait(false);
            }
            else
            {
                await lab.SaveNamedBuildAsync(character, realm, slot, characterClass.Number, current).ConfigureAwait(false);
            }

            await player.ShowLocalizedBlueMessageAsync("BuildPresetSaved", slot).ConfigureAwait(false);
            return;
        }

        var build = operation == "respec" ? (ClassNumber: (int)characterClass.Number, Targets: minimum) : lab is null
            ? await persistence.ReadBuildPresetAsync(character, slot).ConfigureAwait(false)
            : await ReadLabTargetsAsync(lab, character, realm, slot).ConfigureAwait(false);
        if (build is not { } target || target.ClassNumber != characterClass.Number
            || CalculateCost(target.Targets, current, maximum, lab is null ? null : minimum) is not { } cost
            || character.LevelUpPoints < 0 || (long)character.LevelUpPoints - cost is < 0 or > ushort.MaxValue
            || (lab is not null && target.Targets.Where((value, index) => value < current[index]).Any()
                && player.Inventory?.EquippedItems.Any() != false))
        {
            await player.ShowLocalizedBlueMessageAsync("BuildPresetDoesNotFit").ConfigureAwait(false);
            return;
        }

        if (!target.Targets.SequenceEqual(current))
        {
            var previousPoints = character.LevelUpPoints;
            for (var index = 0; index < Attributes.Length; index++)
            {
                if (target.Targets[index] != current[index])
                {
                    attributes[Attributes[index]] = target.Targets[index];
                }
            }

            character.LevelUpPoints -= cost;
            try
            {
                await persistence.SaveCharacterExchangeAsync(character).ConfigureAwait(false);
            }
            catch
            {
                // The atomic context is poisoned on failure, including an uncertain commit.
                for (var index = 0; index < Attributes.Length; index++)
                {
                    if (target.Targets[index] != current[index])
                    {
                        attributes[Attributes[index]] = current[index];
                    }
                }

                character.LevelUpPoints = previousPoints;
                await player.DisconnectAsync().ConfigureAwait(false);
                throw;
            }

            await player.ResetComboProgressAsync().ConfigureAwait(false);
            await player.InvokeViewPlugInAsync<IUpdateCharacterBaseStatsPlugIn>(p => p.UpdateCharacterBaseStatsAsync()).ConfigureAwait(false);
            await player.InvokeViewPlugInAsync<IUpdateCharacterStatsPlugIn>(p => p.UpdateCharacterStatsAsync()).ConfigureAwait(false);
        }

        if (operation == "respec")
        {
            await player.ShowBlueMessageAsync("Attribute points refunded.").ConfigureAwait(false);
        }
        else
        {
            await player.ShowLocalizedBlueMessageAsync("BuildPresetApplied", slot).ConfigureAwait(false);
        }
    }

    private static async ValueTask<(int ClassNumber, int[] Targets)?> ReadLabTargetsAsync(
        ILabBuildPresetContext lab, MUnique.OpenMU.DataModel.Entities.Character character, string realm, int slot)
    {
        var result = await lab.ReadNamedBuildAsync(character, realm, slot).ConfigureAwait(false);
        return result is { } saved ? (saved.ClassNumber, saved.Targets) : null;
    }

    private static int ReadLimit(string variable, int fallback, int minimum, int maximum)
    {
        return int.TryParse(Environment.GetEnvironmentVariable(variable), out var value)
            ? Math.Clamp(value, minimum, maximum)
            : fallback;
    }

    internal static int? CalculateCost(int[] targets, int[] current, int[] maximum, int[]? minimum = null)
    {
        if (targets.Length != current.Length)
        {
            return null;
        }

        var cost = 0;
        for (var index = 0; index < current.Length; index++)
        {
            if (targets[index] < (minimum?[index] ?? current[index]) || targets[index] > maximum[index])
            {
                return null;
            }

            cost += targets[index] - current[index];
        }

        return cost;
    }
}
