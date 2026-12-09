using MediatR;

using ProfitFox.Domain.ValueObjects.MarketData;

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
///     The payments of the page, the newest first, with their rates as fractions, and whether older ones are there for the
///     next page; <see cref="Loading" /> while the service loads them. A share of MOEX has none. Null for a pair outside the
///     set.
/// </summary>
public sealed record PairFundingPaymentsInternal(bool Loading, int Page, IReadOnlyList<FundingRatePoint> Items, bool HasMore);
