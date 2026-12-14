using ProfitFox.Domain.ValueObjects.Graph.Enums;

namespace ProfitFox.Domain.ValueObjects.Candidates;

/// <summary>
///     The choices of the journal and of the summary of candidates (change add-idea-candidate-shadow, design.md, decision 5): an
///     interval of the time the ideas became available, UTC, the version of the rule, a combination or a part of it, a side and
///     a state of the row, a page of the journal.
/// </summary>
public sealed record CandidateListQuery
{
    public DateTimeOffset? From { get; init; }

    public DateTimeOffset? To { get; init; }

    public string? Version { get; init; }

    public Guid? StrategyId { get; init; }

    public int? StrategyVersion { get; init; }

    public string? Timeframe { get; init; }

    public EntrySide? Side { get; init; }

    public CandidateRowState? State { get; init; }

    public int Page { get; init; } = 1;

    public int PageSize { get; init; } = 50;

    public int Offset => (Page - 1) * PageSize;
}

/// <summary>
///     The state of a row of the journal: no decision yet, not admitted (skipped, a duplicate, a conflict, late), waiting for
///     the virtual entry, an open virtual position, a closed one with a result, an attempt with no execution (unfilled or
///     expired), or short of data.
/// </summary>
public enum CandidateRowState
{
    Pending,
    Rejected,
    Waiting,
    Open,
    Closed,
    Unfilled,
    Insufficient
}
