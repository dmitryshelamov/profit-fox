using ProfitFox.Domain.Entities.Candidates.Enums;
using ProfitFox.Domain.ValueObjects.Graph.Enums;

namespace ProfitFox.Domain.Entities.Candidates;

/// <summary>
///     The event of the pilot about a fresh idea (change add-idea-candidate-shadow, design.md, decision 2): written once, in
///     the transaction of the first insert of the idea, with the moment it became available, its candle, pair, side,
///     strategy, timeframe and score then and the version of the profile; then the decision on it with its reason, the group
///     of its pair and candle, the representative of the group and the attempt the group got.
/// </summary>
public sealed class CandidateEvent
{
    public required Guid IdeaId { get; init; }

    public required string ProfileVersion { get; init; }

    public required string Symbol { get; init; }

    public required EntrySide Side { get; init; }

    public required Guid StrategyId { get; init; }

    public required int StrategyVersion { get; init; }

    public required string Timeframe { get; init; }

    /// <summary>
    ///     The close of the signal candle.
    /// </summary>
    public required DateTimeOffset Moment { get; init; }

    public required DateTimeOffset AvailableAt { get; init; }

    public required decimal Score { get; init; }

    /// <summary>
    ///     The priority of the combination of the idea in its profile, 0 the highest.
    /// </summary>
    public required int Priority { get; init; }

    public CandidateDecision Decision { get; set; } = CandidateDecision.Pending;

    public string? ReasonCode { get; set; }

    public Guid? GroupId { get; set; }

    public Guid? RepresentativeId { get; set; }

    public Guid? AttemptId { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }
}
