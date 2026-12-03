// <copyright file="RageSkillAttackActionTest.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Tests;

using MUnique.OpenMU.Persistence.BasicModel;
using MUnique.OpenMU.GameLogic.Attributes;
using MUnique.OpenMU.GameLogic.PlayerActions.Skills;

/// <summary>
/// Tests the <see cref="RageSkillAttackAction"/>.
/// </summary>
[TestFixture]
internal class RageSkillAttackActionTest
{
    /// <summary>
    /// Tests that a rage attack during a map change (no current map) is ignored
    /// instead of throwing a <see cref="NullReferenceException"/>.
    /// </summary>
    [Test]
    public async ValueTask AttackWithoutMapIsIgnoredAsync()
    {
        var player = await PlayerTestHelper.CreatePlayerAsync().ConfigureAwait(false);
        await player.SkillList!.AddLearnedSkillAsync(new Skill { Number = 263, Range = 4 }).ConfigureAwait(false);
        player.CurrentMap = null;

        Assert.DoesNotThrowAsync(async () => await new RageSkillAttackAction().AttackAsync(player, 0xFFFF, 263).ConfigureAwait(false));
    }

    /// <summary>A native rage cast consumes its server-defined resources once, or is rejected.</summary>
    /// <param name="mana">The amount available before attempting the cast.</param>
    /// <param name="ability">The amount of AG available before attempting the cast.</param>
    /// <param name="accepted">Whether the cast should consume resources.</param>
    [TestCase(30, 20, true)]
    [TestCase(5, 20, false)]
    [TestCase(30, 2, false)]
    public async Task AttackUsesNativeResourceRequirementsAsync(int mana, int ability, bool accepted)
    {
        using var baseline = await PlayerTestHelper.CreatePlayerAsync().ConfigureAwait(false);
        var character = PlayerTestHelper.CreateCharacter(baseline.GameContext);
        character.CharacterClass!.StatAttributes.Add(new MUnique.OpenMU.DataModel.Configuration.StatAttributeDefinition(Stats.CurrentAbility, 0, false));
        using var player = await PlayerTestHelper.CreatePlayerAsync(baseline.GameContext, character).ConfigureAwait(false);
        using var target = await PlayerTestHelper.CreatePlayerAsync(player.GameContext).ConfigureAwait(false);
        await player.ClientReadyAfterMapChangeAsync().ConfigureAwait(false);
        await target.ClientReadyAfterMapChangeAsync().ConfigureAwait(false);
        var skill = new Skill { Number = 263, Range = 4 };
        skill.ConsumeRequirements.Add(new AttributeRequirement { Attribute = Stats.CurrentMana, MinimumValue = 10 });
        skill.ConsumeRequirements.Add(new AttributeRequirement { Attribute = Stats.CurrentAbility, MinimumValue = 4 });
        await player.SkillList!.AddLearnedSkillAsync(skill).ConfigureAwait(false);
        player.Attributes![Stats.CurrentMana] = mana;
        player.Attributes[Stats.CurrentAbility] = ability;

        await new RageSkillAttackAction().AttackAsync(player, target.Id, (ushort)skill.Number).ConfigureAwait(false);

        Assert.That(player.Attributes[Stats.CurrentMana], Is.EqualTo(mana - (accepted ? 10 : 0)));
        Assert.That(player.Attributes[Stats.CurrentAbility], Is.EqualTo(ability - (accepted ? 4 : 0)));
    }
}
