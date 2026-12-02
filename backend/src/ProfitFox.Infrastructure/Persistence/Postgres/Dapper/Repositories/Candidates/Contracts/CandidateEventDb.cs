namespace ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Candidates.Contracts;

/// <summary>
///     A row of <c>candidate_events</c>, with the name of the strategy and the other ideas of the group in the journal.
/// </summary>
internal sealed class CandidateEventDb
{
    public Guid IdeaId { get; init; }

    public string ProfileVersion { get; init; } = "";

    public string Symbol { get; init; } = "";

    public string Side { get; init; } = "";

    public Guid StrategyId { get; init; }

    public int StrategyVersion { get; init; }

    public string Timeframe { get; init; } = "";

    public DateTimeOffset Moment { get; init; }

    public DateTimeOffset AvailableAt { get; init; }

    public decimal Score { get; init; }

    public int Priority { get; init; }

    public string Decision { get; init; } = "";

    public string? ReasonCode { get; init; }

    public Guid? GroupId { get; init; }

    public Guid? RepresentativeId { get; init; }

    public Guid? AttemptId { get; init; }

    public DateTimeOffset? DecidedAt { get; init; }

    public string? StrategyName { get; init; }

    public Guid[]? Related { get; init; }
}
