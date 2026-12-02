namespace ProfitFox.Presentation.Contracts.Candidates;

/// <summary>
///     A row of the journal of candidates (change add-idea-candidate-shadow, spec idea-candidate-shadow «Решение объяснимо
///     оператору»): the idea — its pair, strategy with version, timeframe, side (<c>long</c>, <c>short</c>), the close of its
///     candle, when it became available and its score then, in milliseconds —, the version of the rule, the decision
///     (<c>pending</c>, <c>admitted</c>, <c>skipped</c>, <c>duplicate</c>, <c>conflict</c>, <c>late</c>) with its reason, the
///     representative of the group and the other ideas of the group, the state of the row (<c>pending</c>, <c>rejected</c>,
///     <c>waiting</c>, <c>open</c>, <c>closed</c>, <c>unfilled</c>, <c>insufficient</c>) and, on the row of the admitted
///     representative only, the virtual attempt of the group.
/// </summary>
public sealed record CandidateResponse(
    Guid IdeaId,
    string Symbol,
    Guid StrategyId,
    string Strategy,
    int StrategyVersion,
    string Timeframe,
    string Side,
    long Moment,
    long AvailableAt,
    decimal Score,
    string ProfileVersion,
    string Decision,
    string? ReasonCode,
    string? Reason,
    long? DecidedAt,
    Guid? RepresentativeId,
    IReadOnlyList<Guid> Related,
    string State,
    CandidateAttemptResponse? Attempt);

/// <summary>
///     A virtual attempt and its position, all virtual: its state (<c>waiting</c>, <c>open</c>, <c>closed</c>,
///     <c>unfilled</c>, <c>expired</c>, <c>insufficient</c>) with its reason, whether its exit is known and not priced yet,
///     the quantity and the frozen plan, the times of the decision, the delay and the deadline, the book of the decision, the
///     entry and the exit with the time of the request, of the exchange and of the answer, the reason of the exit
///     (<c>stop</c>, <c>target</c>, <c>time</c>) and whether its minute touched both levels, and the result in parts, in
///     USDT, in basis points of the entry notional and in R — none while it is not closed or short of data. Times in
///     milliseconds.
/// </summary>
public sealed record CandidateAttemptResponse(
    Guid Id,
    string State,
    string? ReasonCode,
    string? Reason,
    bool Exiting,
    decimal Quantity,
    decimal ReferencePrice,
    decimal StopPrice,
    decimal TargetPrice,
    long Until,
    long DecidedAt,
    long DueAt,
    long Deadline,
    decimal? DecisionBid,
    decimal? DecisionAsk,
    decimal? DecisionPrice,
    long? DecisionBookAt,
    long? EntryRequestedAt,
    long? EntryExchangeAt,
    long? EntryReceivedAt,
    decimal? EntryPrice,
    decimal? EntryBest,
    string? ExitReason,
    bool Ambiguous,
    long? TriggerAt,
    long? ExitRequestedAt,
    long? ExitExchangeAt,
    long? ExitReceivedAt,
    decimal? ExitPrice,
    decimal? Gross,
    decimal? Fees,
    decimal? Funding,
    decimal? Net,
    decimal? NetBps,
    decimal? NetR,
    decimal? Reserve,
    long? FinishedAt,
    int Requests);

/// <summary>
///     A page of the journal of candidates, the newest available first.
/// </summary>
public sealed record CandidatePageResponse(IReadOnlyList<CandidateResponse> Items, int Total, int Page, int PageSize);
