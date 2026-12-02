using ProfitFox.Domain.Entities.Candidates;
using ProfitFox.Domain.Entities.Candidates.Enums;

namespace ProfitFox.Domain.ValueObjects.Candidates;

/// <summary>
///     The decision on one event of a group: its kind, its reason and the idea that represents the group.
/// </summary>
public sealed record CandidateEventDecision(Guid IdeaId, CandidateDecision Decision, CandidateReason Reason, Guid? RepresentativeId);

/// <summary>
///     The decision on a group of a pair and a candle (change add-idea-candidate-shadow, design.md, decision 2), written in
///     one transaction: the decisions of its events, and with an admission the attempt to reserve with its place in the limit
///     of its UTC day. <see cref="DailyLimit" /> is the limit of the profile of the representative.
/// </summary>
public sealed record CandidateGroupDecision(
    Guid GroupId,
    string Symbol,
    DateTimeOffset Moment,
    string ProfileVersion,
    DateTimeOffset FirstAvailableAt,
    DateTimeOffset DecidedAt,
    CandidateReason Reason,
    Guid? RepresentativeId,
    IReadOnlyList<CandidateEventDecision> Events,
    CandidateAttempt? Attempt,
    int DailyLimit);

/// <summary>
///     How a decision was written: as asked; refused because the group was decided already — the events were then written as
///     late; refused because the daily limit was reached or the pair holds an active attempt — nothing was reserved, and the
///     decision is to be written again as skipped with that reason.
/// </summary>
public enum CandidateDecisionResult
{
    Written,
    AlreadyDecided,
    DailyLimit,
    PairBusy
}
