using System.Text.Json.Serialization;

namespace ProfitFox.Presentation.Contracts.Market;

/// <summary>
///     The funding of a pair for its tab «Фандинг» (change redesign-pair-page, spec pair-funding-costs «Фандинг в ответе
///     API»): the rate of the next payment, a fraction; the time of the next payment in milliseconds and the step of the
///     payments in hours, null with fewer than two payments known; the sums of the rates of the payments of 1, 7, 30 and 365
///     days with how many there were and the days the history covers; the rate of a year, null for a history shorter than 30
///     days. An empty value comes as null, not left out; <see cref="Loading" /> while the service loads the payments. A share
///     of MOEX has no period.
/// </summary>
public sealed record PairFundingResponse(
    string Symbol,
    bool Loading,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Rate,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? NextPayment,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? StepHours,
    IReadOnlyList<FundingPeriodResponse> Periods,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Annual);

/// <summary>
///     The payments of the last <see cref="Days" /> days: the sum of their rates, a fraction, how many there were, and the
///     days the history of the pair covers — fewer than <see cref="Days" /> for a pair younger than the period.
/// </summary>
public sealed record FundingPeriodResponse(int Days, double Sum, int Count, int CoveredDays);

/// <summary>
///     A page of the funding payments of a pair, the newest first (spec pair-funding-costs «Таблица выплат»): their times in
///     milliseconds and rates as fractions, and whether older ones are there; <see cref="Loading" /> while the service loads
///     them.
/// </summary>
public sealed record PairFundingPaymentsResponse(string Symbol, bool Loading, int Page, int PageSize, IReadOnlyList<FundingPaymentResponse> Items, bool HasMore);

/// <summary>
///     A funding payment: its time in milliseconds and its rate, a fraction.
/// </summary>
public sealed record FundingPaymentResponse(long Time, double Rate);

/// <summary>
///     The predicted funding rate of a page of the chart of a pair (spec pair-indicators «Прогнозная ставка фандинга»): the
///     last rate of each candle, a fraction, at its open, in milliseconds; none for a candle without a point; the first page
///     has the current candle too. <see cref="Loading" /> while the service loads it.
/// </summary>
public sealed record PairChartFundingRateResponse(string Symbol, string Timeframe, bool Loading, IReadOnlyList<ChartPoint> Points);
