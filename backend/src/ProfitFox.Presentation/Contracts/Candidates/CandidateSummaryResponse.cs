namespace ProfitFox.Presentation.Contracts.Candidates;

/// <summary>
///     The state of the pilot: whether it takes new decisions and by which version, whether a Worker holds its lease now, which
///     one and when it last told, in milliseconds.
/// </summary>
public sealed record CandidatePilotResponse(bool Enabled, bool Live, string? Worker, string? Version, long? ReportedAt);

/// <summary>
///     The steps of the selection with their denominators (spec idea-candidate-shadow «Сводка с явными знаменателями»): the
///     ideas and their groups, the decisions by kind, the attempts by how they ended, the share of executions over the
///     admitted, and the net result in USDT, in basis points and in R over the <see cref="Closed" /> positions with full data
///     — none when there is no such position; a position short of data is counted in <see cref="Insufficient" /> only.
/// </summary>
public sealed record CandidateFunnelResponse(
    int Ideas,
    int Groups,
    int Pending,
    int Admitted,
    int Skipped,
    int Duplicates,
    int Conflicts,
    int Late,
    int Waiting,
    int Filled,
    int Unfilled,
    int Expired,
    int Open,
    int Closed,
    int Insufficient,
    int Wins,
    double? FillRate,
    decimal? SumNet,
    decimal? MeanNet,
    decimal? MeanNetBps,
    decimal? MeanNetR,
    decimal? SumNetAfterReserve);

/// <summary>
///     The funnel of a version of the rule.
/// </summary>
public sealed record CandidateVersionResponse(string Version, CandidateFunnelResponse Funnel);

/// <summary>
///     The funnel of a strategy version, timeframe and side.
/// </summary>
public sealed record CandidateComboResponse(Guid StrategyId, string Strategy, int StrategyVersion, string Timeframe, string Side, CandidateFunnelResponse Funnel);

/// <summary>
///     How many decisions and attempts ended with a reason, by its code and text.
/// </summary>
public sealed record CandidateReasonResponse(string Code, string Reason, int Count);

/// <summary>
///     The summary of the candidates of the choices: the state of the pilot, the versions of the rule the journal holds, the
///     funnel, by version and by combination, and the reasons.
/// </summary>
public sealed record CandidateSummaryResponse(
    CandidatePilotResponse Pilot,
    IReadOnlyList<string> Versions,
    CandidateFunnelResponse Funnel,
    IReadOnlyList<CandidateVersionResponse> ByVersion,
    IReadOnlyList<CandidateComboResponse> Rows,
    IReadOnlyList<CandidateReasonResponse> Reasons);
