namespace ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Candidates.Contracts;

/// <summary>
///     A row of <c>candidate_attempts</c>.
/// </summary>
internal sealed class CandidateAttemptDb
{
    public Guid Id { get; init; }

    public Guid GroupId { get; init; }

    public Guid IdeaId { get; init; }

    public string ProfileVersion { get; init; } = "";

    public string Symbol { get; init; } = "";

    public string Side { get; init; } = "";

    public DateTime UtcDay { get; init; }

    public string State { get; init; } = "";

    public int Revision { get; init; }

    public decimal Quantity { get; init; }

    public decimal ReferencePrice { get; init; }

    public decimal StopPrice { get; init; }

    public decimal TargetPrice { get; init; }

    public DateTimeOffset Until { get; init; }

    public int? FundingIntervalMinutes { get; init; }

    public DateTimeOffset DecidedAt { get; init; }

    public DateTimeOffset DueAt { get; init; }

    public DateTimeOffset Deadline { get; init; }

    public decimal? DecisionBid { get; init; }

    public decimal? DecisionAsk { get; init; }

    public decimal? DecisionPrice { get; init; }

    public DateTimeOffset? DecisionBookAt { get; init; }

    public string? DecisionBook { get; init; }

    public DateTimeOffset? EntryRequestedAt { get; init; }

    public DateTimeOffset? EntryExchangeAt { get; init; }

    public DateTimeOffset? EntryReceivedAt { get; init; }

    public decimal? EntryPrice { get; init; }

    public decimal? EntryBest { get; init; }

    public string? EntryBook { get; init; }

    public DateTimeOffset? CheckedUntil { get; init; }

    public DateTimeOffset? WatchedUntil { get; init; }

    public string? ExitReason { get; init; }

    public bool Ambiguous { get; init; }

    public DateTimeOffset? TriggerAt { get; init; }

    public decimal? TriggerPrice { get; init; }

    public DateTimeOffset? ExitRequestedAt { get; init; }

    public DateTimeOffset? ExitExchangeAt { get; init; }

    public DateTimeOffset? ExitReceivedAt { get; init; }

    public decimal? ExitPrice { get; init; }

    public string? ExitBook { get; init; }

    public decimal? Gross { get; init; }

    public decimal? Fees { get; init; }

    public decimal? Funding { get; init; }

    public decimal? Net { get; init; }

    public decimal? NetBps { get; init; }

    public decimal? NetR { get; init; }

    public decimal? Reserve { get; init; }

    public string? ReasonCode { get; init; }

    public DateTimeOffset? FinishedAt { get; init; }

    public int Requests { get; init; }
}
