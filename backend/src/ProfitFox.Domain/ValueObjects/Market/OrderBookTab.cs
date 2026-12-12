using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Domain.ValueObjects.Market;

/// <summary>
///     The tab «Стакан» of a pair counted from its book now (change add-pair-order-book, design.md, decision 3): the four bands
///     of the depth, the steps of the smallest size of a wall and the one chosen, the tiles and the open walls not smaller
///     than the chosen size, from the farthest ask to the farthest bid, with the gap between the nearest ask and bid as a
///     fraction of the mid. A book without a threshold has no steps, no tiles and no walls.
/// </summary>
public sealed record OrderBookTab(
    IReadOnlyList<BookBandView> Bands,
    IReadOnlyList<BookStep> Steps,
    int Step,
    decimal? MinSize,
    BookTiles? Tiles,
    decimal? Gap,
    IReadOnlyList<BookWallRow> Walls);

/// <summary>
///     A band of the tab: the bids and the asks in USDT, and <see cref="Reach" /> — how far the book is seen, a fraction of the
///     mid — when it does not reach the band on a side; the band is then shown by its reach, not by its numbers.
/// </summary>
public sealed record BookBandView(decimal Percent, decimal? Bid, decimal? Ask, decimal? Reach);

/// <summary>
///     A step of the smallest size of a wall: the threshold of the pair times <see cref="Multiplier" />, rounded to two
///     significant digits, in USDT.
/// </summary>
public sealed record BookStep(int Multiplier, decimal Size);

/// <summary>
///     The tiles of the tab: the shares of the open walls of bids and asks in whole percents and their sums in USDT, the
///     nearest ask and bid, the largest wall, how many walls are open, and how many walls of the last hour started and how
///     many ended cancelled — null while the history is not read.
/// </summary>
public sealed record BookTiles(
    int? BidShare,
    int? AskShare,
    decimal BidSum,
    decimal AskSum,
    BookWallRow? NearestAsk,
    BookWallRow? NearestBid,
    BookWallRow? Largest,
    int Open,
    int? PlacedLastHour,
    int? CancelledLastHour);

/// <summary>
///     A wall as the tab shows it: its status, its size in USDT (what remains of an open wall, what was placed of an ended
///     one), its distance from the mid as a signed fraction, how long it stood in seconds, and its sizes in USDT — what remains
///     of an ended wall is 0.
/// </summary>
public sealed record BookWallRow(
    BookWall Wall,
    WallStatus Status,
    decimal Size,
    decimal? Distance,
    long Seconds,
    decimal PlacedUsd,
    decimal RemainingUsd,
    decimal FilledUsd,
    decimal CancelledUsd);

/// <summary>
///     The status of a wall (spec pair-order-book «Статус стены»): it stands, or how it ended.
/// </summary>
public enum WallStatus
{
    /// <summary>
    ///     «стоит».
    /// </summary>
    Standing,

    /// <summary>
    ///     «исполнена».
    /// </summary>
    Filled,

    /// <summary>
    ///     «снята».
    /// </summary>
    Cancelled,

    /// <summary>
    ///     «ушла из стакана».
    /// </summary>
    OutOfView,

    /// <summary>
    ///     «потеряна».
    /// </summary>
    Lost
}
