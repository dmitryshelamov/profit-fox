using ProfitFox.Domain.Entities.Candidates;

namespace ProfitFox.Domain.ValueObjects.Candidates;

/// <summary>
///     A row of the journal of candidates: the event of an idea with its decision, the name of its strategy, the other ideas of
///     its group and the attempt of the group when it got one.
/// </summary>
public sealed record CandidateRow(CandidateEvent Event, string StrategyName, IReadOnlyList<Guid> Related, CandidateAttempt? Attempt);
