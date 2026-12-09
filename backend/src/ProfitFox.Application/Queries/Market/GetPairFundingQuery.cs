using MediatR;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The funding of a pair for its tab «Фандинг» (change redesign-pair-page, spec pair-funding-costs «Фандинг в ответе
///     API»): the current rate, the next payment, the step of the payments and the sums of four periods.
/// </summary>
public sealed record GetPairFundingQuery(string Symbol) : IRequest<PairFundingInternal?>;

/// <summary>
///     The rate of the next payment, a fraction, null without a snapshot of the pair; the time of the next payment and the
///     step of the payments, null with fewer than two payments known; the sums of the rates of the payments of 1, 7, 30 and
///     365 days; the rate of a year — the sum of 30 days times 365 / 30, null for a history shorter than 30 days;
///     <see cref="Loading" /> while the service loads the payments. A share of MOEX has nothing. Null for a pair outside the
///     set.
/// </summary>
public sealed record PairFundingInternal(
    bool Loading,
    decimal? Rate,
    DateTimeOffset? NextPayment,
    TimeSpan? Step,
    IReadOnlyList<FundingPeriodInternal> Periods,
    decimal? Annual)
{
    /// <summary>
    ///     The payments of the last 30 days, oldest first, with the sums of the 7 days up to each (spec «График выплат»).
    /// </summary>
    public IReadOnlyList<FundingRecentInternal> Recent { get; init; } = [];
}

/// <summary>
///     A payment of the last 30 days: its time, its rate and the sum of the rates of the payments of the 7 days up to it, it
///     included; fractions.
/// </summary>
public sealed record FundingRecentInternal(DateTimeOffset Time, decimal Rate, decimal Accumulated7d);

/// <summary>
///     The payments of the last <see cref="Days" /> days: the sum of their rates, how many there were, and over how many days
///     the history of the pair reaches — fewer than <see cref="Days" /> for a pair younger than the period.
/// </summary>
public sealed record FundingPeriodInternal(int Days, decimal Sum, int Count, int CoveredDays);
