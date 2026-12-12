namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     The columns of the map of the order book of an instrument, as the market-data service tells them (change
///     add-pair-order-book, design.md, decision 8): row <c>n</c> holds the prices from (1 + <see cref="Step" />) to the power
///     of <c>n</c> up to the next row.
/// </summary>
public sealed record BookMap(decimal Step, IReadOnlyList<MapColumn> Columns)
{
    /// <summary>
    ///     How long the service keeps the columns of an interval (spec pair-indicators «Карта стакана на графике»): 10 days of
    ///     5 minutes, 90 days of 15 minutes to 4 hours, 730 days of a day.
    /// </summary>
    public static TimeSpan Kept(TimeSpan interval)
    {
        return interval <= TimeSpan.FromMinutes(5) ? TimeSpan.FromDays(10) : interval >= TimeSpan.FromDays(1) ? TimeSpan.FromDays(730) : TimeSpan.FromDays(90);
    }
}

/// <summary>
///     A column of the map: the period it opens, how many samples it has, and what the levels of each side were worth on
///     average in each row of the price in whole USDT, the rows one after another up from <see cref="BidFrom" /> and
///     <see cref="AskFrom" />.
/// </summary>
public sealed record MapColumn(DateTimeOffset Time, int Samples, int BidFrom, IReadOnlyList<long> Bids, int AskFrom, IReadOnlyList<long> Asks);
