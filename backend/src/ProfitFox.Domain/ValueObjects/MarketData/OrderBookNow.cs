namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     The order book of an instrument now, as the market-data service tells it (change add-pair-order-book, design.md,
///     decision 2): the time of its last sample, the best prices, the spread and the slippage of a market buy and sell of
///     1000 USDT as fractions, the reach of a side the book does not show whole as a fraction of the mid, the depth of each
///     side in the bands of 0.25, 0.5, 1, 2 and 5 % from the mid in USDT, the threshold of a wall in USDT and the walls that
///     stand. A book that is not collected has no <see cref="Time" />, no values, no bands and no walls; one collected less
///     than an hour has no threshold and no walls.
/// </summary>
public sealed record OrderBookNow(
    DateTimeOffset? Time,
    decimal? Bid,
    decimal? Ask,
    decimal? Spread,
    decimal? BuySlippage,
    decimal? SellSlippage,
    decimal? BidReach,
    decimal? AskReach,
    IReadOnlyList<BookBand> Bands,
    decimal? WallThreshold,
    IReadOnlyList<BookWall> Walls)
{
    /// <summary>
    ///     A book that is not collected.
    /// </summary>
    public static readonly OrderBookNow None = new OrderBookNow(null, null, null, null, null, null, null, null, [], null, []);

    /// <summary>
    ///     The middle of the best prices, null without them.
    /// </summary>
    public decimal? Mid => Bid is { } bid && Ask is { } ask ? (bid + ask) / 2 : null;
}

/// <summary>
///     The depth of a band of <see cref="Percent" /> % from the mid: the bids and the asks in it in USDT, null for a side whose
///     book does not reach the band.
/// </summary>
public sealed record BookBand(decimal Percent, decimal? Bid, decimal? Ask);
