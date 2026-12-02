// Licensed under the MIT License. See LICENSE file in the project root for full license information.
namespace MUnique.OpenMU.GameLogic.Resets;

using MUnique.OpenMU.DataModel.Entities;

/// <summary>Returns earned native attribute points for reassignment, without item or buff bonuses.</summary>
public static class RetainedResetPointCalculator
{
    /// <summary>Counts unspent points and points allocated above the class base values.</summary>
    /// <param name="character">The character before its attributes are reset.</param>
    /// <returns>The exact point pool to retain.</returns>
    public static int Calculate(Character character)
    {
        ArgumentNullException.ThrowIfNull(character.CharacterClass);
        var points = character.LevelUpPoints;
        if (points < 0)
        {
            throw new InvalidOperationException("Negative assignable points require review.");
        }

        foreach (var stat in character.CharacterClass.StatAttributes.Where(s => s.IncreasableByPlayer && s.Attribute is not null))
        {
            var value = character.Attributes.SingleOrDefault(a => a.Definition == stat.Attribute)?.Value ?? stat.BaseValue;
            var allocated = value - stat.BaseValue;
            if (!float.IsFinite(allocated) || allocated < 0 || allocated != MathF.Truncate(allocated))
            {
                throw new InvalidOperationException("Invalid native allocated points require review.");
            }

            points = checked(points + checked((int)allocated));
        }

        return points;
    }
}
