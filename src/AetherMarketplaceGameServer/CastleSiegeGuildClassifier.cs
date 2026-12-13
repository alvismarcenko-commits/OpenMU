// <copyright file="CastleSiegeGuildClassifier.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace AetherMarketplaceGameServer;

/// <summary>Evaluates a proposed Castle Siege classification against server-validated objective evidence.</summary>
/// <remarks>This model is disconnected from native payout authority. The caller must supply
/// persistent guild registrations and objective evidence already verified against the cycle,
/// character, guild, map and battle window. The result always requires operator review.</remarks>
public static class CastleSiegeGuildClassifier
{
    /// <summary>Scores registered challengers and leaves contested ties without an allocation.</summary>
    /// <param name="policy">The explicitly selected test policy and evidence thresholds.</param>
    /// <param name="winner">The native, final castle owner.</param>
    /// <param name="registeredGuilds">The native registration snapshot for the cycle.</param>
    /// <param name="objectives">Trusted objective evidence for the cycle.</param>
    /// <returns>The proposed placements and per-guild evidence counts.</returns>
    public static Report Evaluate(Policy policy, Guid winner, IReadOnlySet<Guid> registeredGuilds, IEnumerable<Objective> objectives)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(policy.Version);
        if (policy.MinimumDistinctParticipants < 1 || policy.MinimumDistinctObjectives < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(policy));
        }

        if (winner == Guid.Empty || registeredGuilds.Contains(Guid.Empty))
        {
            throw new ArgumentException("Persistent guild identities are required.");
        }

        var events = new Dictionary<Guid, Objective>();
        var guildByCharacter = new Dictionary<Guid, Guid>();
        foreach (var objective in objectives)
        {
            if (objective.EventId == Guid.Empty || objective.Guild == Guid.Empty || objective.Character == Guid.Empty
                || string.IsNullOrWhiteSpace(objective.ObjectiveId) || objective.AtUtc.Offset != TimeSpan.Zero)
            {
                throw new ArgumentException("Incomplete native objective evidence.", nameof(objectives));
            }

            if (!guildByCharacter.TryAdd(objective.Character, objective.Guild)
                && guildByCharacter[objective.Character] != objective.Guild)
            {
                throw new InvalidOperationException("Native objective evidence attributes one character to multiple guilds.");
            }

            if (!events.TryAdd(objective.EventId, objective) && events[objective.EventId] != objective)
            {
                throw new InvalidOperationException("Conflicting native objective identity.");
            }
        }

        var eventsByGuild = events.Values.ToLookup(e => e.Guild);
        var evidence = registeredGuilds
            .Where(guild => guild != winner)
            .Order()
            .Select(guild =>
            {
                var entries = eventsByGuild[guild].ToArray();
                var participants = entries.Select(e => e.Character).Distinct().Count();
                var targets = entries.Select(e => e.ObjectiveId).Distinct(StringComparer.Ordinal).Count();
                return new GuildEvidence(
                    guild,
                    participants,
                    targets,
                    participants >= policy.MinimumDistinctParticipants && targets >= policy.MinimumDistinctObjectives,
                    entries.Length == 0 ? null : entries.Min(e => e.AtUtc),
                    entries.Select(e => e.EventId).Order().ToArray());
            }).ToArray();

        var rankings = new List<CastleTreasuryIntegrationAdapter.Ranking> { new(1, winner) };
        var contested = new List<Guid>();
        var nextPlace = 2;
        foreach (var tied in evidence.Where(guild => guild.Eligible)
                     .GroupBy(guild => (guild.DistinctObjectives, guild.FirstObjectiveUtc))
                     .OrderByDescending(group => group.Key.DistinctObjectives)
                     .ThenBy(group => group.Key.FirstObjectiveUtc))
        {
            if (nextPlace > 3)
            {
                break;
            }

            var tiedGuilds = tied.Select(guild => guild.Guild).ToArray();
            if (tiedGuilds.Length == 1)
            {
                rankings.Add(new CastleTreasuryIntegrationAdapter.Ranking(nextPlace, tiedGuilds[0]));
            }
            else
            {
                contested.AddRange(tiedGuilds);
            }

            nextPlace += tiedGuilds.Length;
        }

        return new Report(policy.Version, rankings.AsReadOnly(), Array.AsReadOnly(evidence), contested.AsReadOnly());
    }

    /// <summary>Explicit seasonal proposal parameters. A policy version must change when thresholds change.</summary>
    /// <param name="Version">The version recorded in the audit.</param>
    /// <param name="MinimumDistinctParticipants">Minimum participating registered characters with verified objectives.</param>
    /// <param name="MinimumDistinctObjectives">Minimum eligible objective identities credited to a guild.</param>
    public sealed record Policy(string Version, int MinimumDistinctParticipants, int MinimumDistinctObjectives);

    /// <summary>An objective attributed by the native server for the selected battle.</summary>
    /// <param name="EventId">Persistent deduplication key.</param>
    /// <param name="Guild">Guild at the time of registration.</param>
    /// <param name="Character">Persistent character identity.</param>
    /// <param name="ObjectiveId">Canonical objective identity, counted once per guild.</param>
    /// <param name="AtUtc">Trusted server time of the objective.</param>
    public sealed record Objective(Guid EventId, Guid Guild, Guid Character, string ObjectiveId, DateTimeOffset AtUtc);

    /// <summary>Raw evidence for reviewing each registered challenger.</summary>
    /// <param name="Guild">The persistent guild identity.</param>
    /// <param name="DistinctParticipants">Number of distinct characters with objective evidence.</param>
    /// <param name="DistinctObjectives">The score, capped at one credit per canonical objective.</param>
    /// <param name="Eligible">Whether the guild reached both thresholds.</param>
    /// <param name="FirstObjectiveUtc">The server-side tie-breaker.</param>
    /// <param name="EventIds">Deduplicated evidence identifiers.</param>
    public sealed record GuildEvidence(Guid Guild, int DistinctParticipants, int DistinctObjectives, bool Eligible,
        DateTimeOffset? FirstObjectiveUtc, IReadOnlyList<Guid> EventIds);

    /// <summary>A proposal only, requiring administrative review before use.</summary>
    /// <param name="PolicyVersion">The applied policy version.</param>
    /// <param name="Rankings">Proposed placements with the native castle owner in first.</param>
    /// <param name="Evidence">Registered challenger audit records.</param>
    /// <param name="ContestedGuilds">Guilds sharing a tie across a payable rank.</param>
    public sealed record Report(string PolicyVersion, IReadOnlyList<CastleTreasuryIntegrationAdapter.Ranking> Rankings,
        IReadOnlyList<GuildEvidence> Evidence, IReadOnlyList<Guid> ContestedGuilds);
}
