namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     A minute of the order book, or an interval of them, as the market-data service tells it (change add-pair-order-book,
///     design.md, decision 2): how many samples it has, and the mean over them of the spread, the slippage of a market buy
///     and sell of 1000 USDT and the reach of a side the book does not show whole — fractions —, and of the depth of each
///     side in the bands of 0.25, 0.5, 1, 2 and 5 % from the mid in USDT. A value in no sample is null, as the depth of a
///     band wider than the reach of its side.
/// </summary>
public sealed record BookMinute(
    DateTimeOffset Time,
    int Samples,
    decimal? Spread,
    decimal? BuySlippage,
    decimal? SellSlippage,
    decimal? BidReach,
    decimal? AskReach,
    IReadOnlyList<BookBand> Bands);
