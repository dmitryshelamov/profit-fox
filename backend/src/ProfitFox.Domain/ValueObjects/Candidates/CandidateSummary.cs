using ProfitFox.Domain.ValueObjects.Graph.Enums;

namespace ProfitFox.Domain.ValueObjects.Candidates;

/// <summary>
///     The steps of the selection over the chosen ideas with their denominators (change add-idea-candidate-shadow, spec
///     idea-candidate-shadow «Сводка с явными знаменателями»): the events, the groups, the decisions by kind, the attempts and
///     how they ended, and the result over the closed positions with full data only — a position short of data has no result
///     and is not a zero. <see cref="SumNetAfterReserve" /> is the result less the reserve of extra costs of each position.
/// </summary>
public record CandidateFunnel
{
    public int Ideas { get; init; }

    public int Groups { get; init; }

    public int Pending { get; init; }

    public int Admitted { get; init; }

    public int Skipped { get; init; }

    public int Duplicates { get; init; }

    public int Conflicts { get; init; }

    public int Late { get; init; }

    public int Waiting { get; init; }

    public int Filled { get; init; }

    public int Unfilled { get; init; }

    public int Expired { get; init; }

    public int Open { get; init; }

    public int Closed { get; init; }

    public int Insufficient { get; init; }

    public decimal? SumNet { get; init; }

    public decimal? MeanNet { get; init; }

    public decimal? MeanNetBps { get; init; }

    public decimal? MeanNetR { get; init; }

    public decimal? SumNetAfterReserve { get; init; }

    public int Wins { get; init; }
}

/// <summary>
///     A row of the summary by strategy version, timeframe and side.
/// </summary>
public sealed record CandidateSummaryRow(Guid StrategyId, string StrategyName, int StrategyVersion, string Timeframe, EntrySide Side, CandidateFunnel Funnel);

/// <summary>
///     The funnel of one version of the rule.
/// </summary>
public sealed record CandidateVersionSummary(string Version, CandidateFunnel Funnel);

/// <summary>
///     How many events got a reason.
/// </summary>
public sealed record CandidateReasonCount(string Code, int Count);

/// <summary>
///     The summary of the candidates of the choices: the whole funnel, the funnel by version of the rule and by combination,
///     and the reasons of the decisions and of the attempts.
/// </summary>
public sealed record CandidateSummary(
    CandidateFunnel Funnel,
    IReadOnlyList<CandidateVersionSummary> Versions,
    IReadOnlyList<CandidateSummaryRow> Rows,
    IReadOnlyList<CandidateReasonCount> Reasons);

/// <summary>
///     The state of the pilot as its processor tells it: the Worker that holds the lease and whether it holds now, whether
///     the pilot takes new decisions and by which version, and when it was told.
/// </summary>
public sealed record CandidatePilotState(string? Worker, bool Live, bool Enabled, string? Version, DateTimeOffset? ReportedAt);
