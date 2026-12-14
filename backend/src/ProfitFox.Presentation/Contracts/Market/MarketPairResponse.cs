namespace ProfitFox.Presentation.Contracts.Market;

/// <summary>
///     A pair of the market (change add-ideas-and-market, spec market-overview «Снимок рынка»): the last price, the changes
///     over 1, 4 and 24 hours as fractions, the turnover of 24 hours in USDT, the open interest in coins and in USDT, the
///     funding rate as a fraction, the next payment and the time of the snapshot in milliseconds, and its open ideas. A value
///     the scanner has not counted is null. <see cref="Kind" /> — the kind of the pair, <c>crypto</c> or <c>stock</c> (change
///     add-instrument-kind-filter, decision 4), or <c>moex</c> for a share (change add-moex-shares). <see cref="Exchange" /> —
///     <c>bybit</c> or <c>tinvest</c>, <see cref="Currency" /> of the price and the turnover — <c>USDT</c> or <c>RUB</c>,
///     <see cref="Share" /> — the terms of a share, and <see cref="Trading" /> — the state of its trading on its page.
///     <see cref="Pump" /> — its last event of the pump not older than the showing of the settings (change add-pump-events).
///     <see cref="Windows" /> — the windows of 5 minutes to 24 hours of the page of one pair (change add-pair-window-stats,
///     change redesign-pair-page); null in
///     the rows of the list and for a pair whose snapshot has none yet.
/// </summary>
public sealed record MarketPairResponse(
    string Symbol,
    string Kind,
    double? Price,
    double? Change1h,
    double? Change4h,
    double? Change24h,
    double? Turnover24h,
    double? OpenInterest,
    double? OpenInterestUsdt,
    double? FundingRate,
    long? NextFunding,
    long? UpdatedAt,
    IReadOnlyList<IdeaBadgeResponse> Ideas,
    string Exchange,
    string Currency,
    ShareTermsResponse? Share = null,
    TradingStateResponse? Trading = null,
    PumpBadgeResponse? Pump = null,
    IReadOnlyList<PairWindowResponse>? Windows = null);

/// <summary>
///     A window of the snapshot of a pair (change add-pair-window-stats, spec pair-windows; change redesign-pair-page): its
///     length in minutes, the change of the price as a fraction, the turnover in the currency of the pair, the volume, the
///     share of the volume the buyers started as a fraction, the net buys in the currency of the pair, the change of the
///     open interest in coins as a fraction, the sum of the funding payments as a fraction and the status by the price and the
///     open interest: <c>longsOpening</c>, <c>shortsOpening</c>, <c>shortsClosing</c> or <c>longsClosing</c>. An empty value
///     is null; a share has no open interest, no funding and no status.
/// </summary>
public sealed record PairWindowResponse(
    int Minutes,
    double? Change,
    double? Turnover,
    double? Volume,
    double? BuyShare,
    double? NetBuys,
    double? OpenInterestChange,
    double? FundingSum,
    string? Status);

/// <summary>
///     The terms of a share (change add-moex-shares, spec market-history «Условия акции»): its <c>uid</c> at T-Invest, the name
///     of the company (empty when the catalog has none), the lot in pieces, the step of the price and whether a short is
///     allowed.
/// </summary>
public sealed record ShareTermsResponse(string Uid, string Name, double Lot, double PriceStep, bool ShortEnabled);

/// <summary>
///     The state of the trading of a share: whether the main session goes, and the start of the next one in milliseconds
///     when it does not and the schedule knows it.
/// </summary>
public sealed record TradingStateResponse(bool Open, long? NextOpen);

/// <summary>
///     An open idea as a row of the market shows it.
/// </summary>
public sealed record IdeaBadgeResponse(string Strategy, string Timeframe, string Side);

/// <summary>
///     A page of the market and the time of its snapshot in milliseconds.
/// </summary>
public sealed record MarketPageResponse(IReadOnlyList<MarketPairResponse> Items, int Total, int Page, int PageSize, bool FilterGone, long? UpdatedAt);
