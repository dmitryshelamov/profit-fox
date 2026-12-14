using MediatR;

using ProfitFox.Domain.ValueObjects.Lists;
using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     A pair of the set of pairs with its snapshot (spec market-overview «Страница пары»); null for a pair outside the set.
/// </summary>
public sealed record GetMarketPairQuery(string Symbol) : IRequest<MarketPairInternal?>;

/// <summary>
///     The pair and its row of the market, null before the scanner wrote one.
/// </summary>
public sealed record MarketPairInternal(Instrument Pair, MarketPairRow? Row)
{
    /// <summary>
    ///     The state of the trading of a share (change add-moex-shares, spec market-overview «Страница акции»); null for a pair.
    /// </summary>
    public TradingState? Trading { get; init; }
}

/// <summary>
///     Whether the main session of a share goes now, and when the next one opens when it does not and the schedule knows it.
/// </summary>
public sealed record TradingState(bool Open, DateTimeOffset? NextOpen);
