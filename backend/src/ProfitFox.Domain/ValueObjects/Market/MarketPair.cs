using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Domain.ValueObjects.Market;

/// <summary>
///     The snapshot of a pair (change add-ideas-and-market, spec market-overview «Снимок рынка»): the last price — the close
///     of its last minute —, the change of the price over 1, 4 and 24 hours as fractions, the turnover of 24 hours in USDT,
///     the open interest in coins and in USDT, the funding rate, the time of the next payment and when it was taken. A
///     change or a turnover a pair is too young for is null. The kind of the pair (change add-instrument-kind-filter,
///     decision 3) comes from the last set of pairs; a pair made without one is crypto. A share of the set of shares (change
///     add-moex-shares, spec market-overview «Снимок акции») has its price and turnover in roubles, no open interest and no
///     funding, the exchange <see cref="Exchange.TInvest" /> and its <see cref="Share" /> terms.
/// </summary>
public sealed record MarketPair(
    string Symbol,
    decimal Price,
    decimal? Change1h,
    decimal? Change4h,
    decimal? Change24h,
    decimal? Turnover24h,
    decimal? OpenInterest,
    decimal? OpenInterestUsdt,
    decimal? FundingRate,
    DateTimeOffset? NextFunding,
    DateTimeOffset UpdatedAt,
    InstrumentKind Kind = InstrumentKind.Crypto)
{
    public Exchange Exchange { get; init; } = Exchange.Bybit;

    /// <summary>
    ///     The terms of a share; null for a pair.
    /// </summary>
    public ShareTerms? Share { get; init; }

    /// <summary>
    ///     The windows of 1 to 24 hours, shortest first (change add-pair-window-stats); empty for a snapshot taken without
    ///     them.
    /// </summary>
    public IReadOnlyList<PairWindow> Windows { get; init; } = [];

    /// <summary>
    ///     The currency of the price and the turnover: <c>USDT</c> for a pair, <c>RUB</c> for a share.
    /// </summary>
    public string Currency => Currencies.Of(Exchange);
}
