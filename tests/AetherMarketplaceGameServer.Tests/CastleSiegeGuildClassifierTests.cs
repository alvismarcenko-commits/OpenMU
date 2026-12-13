// <copyright file="CastleSiegeGuildClassifierTests.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace AetherMarketplaceGameServer.Tests;

using static AetherMarketplaceGameServer.CastleSiegeGuildClassifier;

[TestFixture]
public sealed class CastleSiegeGuildClassifierTests
{
    [Test]
    public void RanksVerifiedChallengersWithoutCountingRepeatedTargets()
    {
        var winner = Guid.NewGuid();
        var second = Guid.NewGuid();
        var third = Guid.NewGuid();
        var fourth = Guid.NewGuid();
        var farmer = Guid.NewGuid();
        var unregistered = Guid.NewGuid();
        var now = DateTimeOffset.UnixEpoch;
        var firstHit = Observe(second, "gate", now);
        Objective[] events =
        [
            firstHit, firstHit,
            Observe(second, "statue", now.AddSeconds(1)),
            Observe(third, "gate", now.AddSeconds(2)), Observe(third, "statue", now.AddSeconds(3)),
            Observe(fourth, "gate", now.AddSeconds(4)), Observe(fourth, "statue", now.AddSeconds(5)),
            Observe(farmer, "gate", now), Observe(farmer, "gate", now.AddSeconds(1)),
            Observe(unregistered, "gate", now), Observe(unregistered, "statue", now)
        ];

        var report = Evaluate(new Policy("test-v1", 2, 2), winner, new HashSet<Guid> { winner, second, third, fourth, farmer }, events);

        Assert.That(report.Rankings.Select(ranking => ranking.Guild), Is.EqualTo(new[] { winner, second, third }));
        Assert.That(report.Evidence.Single(value => value.Guild == second).EventIds, Has.Count.EqualTo(2));
        Assert.That(report.Evidence.Single(value => value.Guild == farmer).Eligible, Is.False);
        Assert.That(report.Evidence.Single(value => value.Guild == fourth).Eligible, Is.True);
        Assert.That(report.Evidence.Any(value => value.Guild == unregistered), Is.False);
    }

    [Test]
    public void ExactTieLeavesTheContestedAwardsUnassigned()
    {
        var winner = Guid.NewGuid();
        var challenger = Guid.NewGuid();
        var opponent = Guid.NewGuid();
        var now = DateTimeOffset.UnixEpoch;
        var report = Evaluate(new Policy("test-v1", 1, 1), winner,
            new HashSet<Guid> { winner, challenger, opponent },
            new[] { Observe(challenger, "gate", now), Observe(opponent, "gate", now) });

        Assert.That(report.Rankings.Select(value => value.Guild), Is.EqualTo(new[] { winner }));
        Assert.That(report.ContestedGuilds, Is.EquivalentTo(new[] { challenger, opponent }));
    }

    [Test]
    public void ConflictingEventReplayCannotBeRanked()
    {
        var winner = Guid.NewGuid();
        var challenger = Guid.NewGuid();
        var evidence = Observe(challenger, "gate", DateTimeOffset.UnixEpoch);
        Assert.Throws<InvalidOperationException>(() => Evaluate(new Policy("test-v1", 1, 1), winner,
            new HashSet<Guid> { winner, challenger }, new[] { evidence, evidence with { ObjectiveId = "statue" } }));
    }

    [Test]
    public void OneCharacterCannotQualifyTwoRegisteredGuilds()
    {
        var winner = Guid.NewGuid();
        var challenger = Guid.NewGuid();
        var opponent = Guid.NewGuid();
        var evidence = Observe(challenger, "gate", DateTimeOffset.UnixEpoch);
        var reassigned = evidence with { EventId = Guid.NewGuid(), Guild = opponent };

        Assert.Throws<InvalidOperationException>(() => Evaluate(new Policy("test-v1", 1, 1), winner,
            new HashSet<Guid> { winner, challenger, opponent }, new[] { evidence, reassigned }));
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void RanksOnlyTheNativeWinnerAndEligibleRegisteredChallengers(int guildCount)
    {
        var guilds = Enumerable.Range(0, guildCount).Select(_ => Guid.NewGuid()).ToArray();
        var objectives = guilds.Skip(1).SelectMany((guild, index) => new[]
        {
            Observe(guild, "gate", DateTimeOffset.UnixEpoch.AddSeconds(index * 2)),
            Observe(guild, "statue", DateTimeOffset.UnixEpoch.AddSeconds((index * 2) + 1)),
        });
        var report = Evaluate(new Policy("simulation-v1", 2, 2), guilds[0], guilds.ToHashSet(), objectives);

        Assert.That(report.Rankings.Select(ranking => ranking.Guild), Is.EqualTo(guilds));
        Assert.That(report.ContestedGuilds, Is.Empty);
    }

    private static Objective Observe(Guid guild, string target, DateTimeOffset time)
        => new(Guid.NewGuid(), guild, Guid.NewGuid(), target, time);
}
