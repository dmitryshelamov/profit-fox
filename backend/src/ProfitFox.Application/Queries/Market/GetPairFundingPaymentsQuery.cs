using MediatR;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     A page of the funding payments of a pair, the newest first, 50 a page (change redesign-pair-page, spec
///     pair-funding-costs «Таблица выплат»).
/// </summary>
public sealed record GetPairFundingPaymentsQuery(string Symbol, int Page) : IRequest<PairFundingPaymentsInternal?>
{
    /// <summary>
    ///     How many payments a page has.
    /// </summary>
    public const int PageSize = 50;
}

/// <summary>
///     The payments of the page, the newest first, and whether older ones are there for the next page;
///     <see cref="Loading" /> while the service loads them. A share of MOEX has none. Null for a pair outside the set.
/// </summary>
public sealed record PairFundingPaymentsInternal(bool Loading, int Page, IReadOnlyList<FundingPaymentRowInternal> Items, bool HasMore)
{
    /// <summary>
    ///     Whether the candles of the prices failed or still load: the column «Цена» has dashes, and the page is kept as briefly
    ///     as a failure (review of group 11).
    /// </summary>
    public bool Partial { get; init; }
}

/// <summary>
///     A row of the table of the payments (spec pair-funding-costs «Колонки таблицы выплат»): the time and the rate, a
///     fraction; the rate of a year — the rate times 8760 over the step in hours to the payment before, the step of the next
///     one for the oldest payment known, null for a single one —; the sum of the rates of the 7 days up to it, it included;
///     the open of the hourly candle of its hour, null without it.
/// </summary>
public sealed record FundingPaymentRowInternal(DateTimeOffset Time, decimal Rate, decimal? Annual, decimal Accumulated7d, decimal? Price);
