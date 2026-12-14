using System.Text.Json.Serialization;

namespace ProfitFox.Presentation.Contracts.Market;

/// <summary>
///     The order book of a pair for the tab «Стакан» (change add-pair-order-book, spec pair-order-book «Стакан в ответе
///     API»): the time of the book in milliseconds, null for a book that is not collected; the mid; the spread and the reach of
///     each side as fractions of the mid, a reach only when the side is not seen whole; the four bands of 0.5, 1, 2 and 5 %;
///     the threshold of a wall in USDT, null for the first hour; the steps of the smallest size of a wall and the multiplier
///     chosen; the tiles, null without a threshold; the gap between the nearest ask and bid as a fraction of the mid; and the
///     open walls not smaller than the step, from the farthest ask to the farthest bid. An empty value comes as null.
/// </summary>
public sealed record PairOrderBookResponse(
    string Symbol,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? Time,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Mid,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Spread,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? BidReach,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? AskReach,
    IReadOnlyList<BookBandResponse> Bands,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? WallThreshold,
    IReadOnlyList<BookStepResponse> Steps,
    int Step,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] BookTilesResponse? Tiles,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Gap,
    IReadOnlyList<BookWallResponse> Walls);

/// <summary>
///     A band of <see cref="Percent" /> % from the mid: the bids and the asks in it in USDT, and <see cref="Reach" /> — how far
///     the book is seen, a fraction of the mid — when it does not reach the band on a side; the band is then shown by it.
/// </summary>
public sealed record BookBandResponse(
    double Percent,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Bid,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Ask,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Reach);

/// <summary>
///     A step of the smallest size of a wall: the threshold of the pair times <see cref="Multiplier" />, on two significant
///     digits, in USDT.
/// </summary>
public sealed record BookStepResponse(int Multiplier, double Size);

/// <summary>
///     The tiles of the tab: the shares of the open walls of bids and asks in whole percents, null without walls, their sums in
///     USDT, the nearest ask and bid, the largest wall, how many walls are open, and how many walls started in the last hour
///     and how many ended cancelled in it — null while the history is not read.
/// </summary>
public sealed record BookTilesResponse(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? BidShare,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? AskShare,
    double BidSum,
    double AskSum,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] BookWallResponse? NearestAsk,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] BookWallResponse? NearestBid,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] BookWallResponse? Largest,
    int Open,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? PlacedLastHour,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? CancelledLastHour);

/// <summary>
///     A wall: the side <c>bid</c> or <c>ask</c>, the price, its start and end in milliseconds, its status (<c>standing</c>,
///     <c>filled</c>, <c>cancelled</c>, <c>outOfView</c>, <c>lost</c>), the sizes in coins — placed, remaining (0 of an ended
///     wall), filled and cancelled — with the number of trades that filled it, the size in USDT (what remains of an open wall,
///     what was placed of an ended one), the same four sizes in USDT, its distance from the mid as a signed fraction, and how
///     long it stood in seconds.
/// </summary>
public sealed record BookWallResponse(
    string Side,
    double Price,
    long StartedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? EndedAt,
    string Status,
    double Placed,
    double Remaining,
    double Filled,
    double Cancelled,
    int Fills,
    double Size,
    double PlacedUsd,
    double RemainingUsd,
    double FilledUsd,
    double CancelledUsd,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Distance,
    long Seconds);

/// <summary>
///     A page of the history of walls of a pair (change add-pair-order-book, spec pair-order-book «Таблица «Открытые /
///     История»»): the walls of 90 days not smaller than the step, from the latest start back, <see cref="PageSize" /> a page,
///     the cursor of the page after it — given back in <c>after</c>, null after the last page —, and how many walls stood in
///     the last 24 hours — at most 1000, with <see cref="LastDayMore" /> when more did.
/// </summary>
public sealed record PairBookWallsResponse(
    string Symbol,
    int PageSize,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Next,
    IReadOnlyList<BookWallResponse> Items,
    int LastDay,
    bool LastDayMore);

/// <summary>
///     The book of a page of the chart of a pair (change add-pair-order-book, spec pair-indicators «Панели глубины и перевеса
///     стакана», «Панели спреда и проскальзывания»): a row a candle with minutes of the book, its open in milliseconds; the
///     first page has the current candle too, from its minutes so far.
/// </summary>
public sealed record PairChartOrderBookResponse(string Symbol, string Timeframe, IReadOnlyList<BookCandleResponse> Candles);

/// <summary>
///     The book of a candle: how many samples its minutes have, and their means of the spread, the slippage of a market buy
///     and sell of 1000 USDT and the reach of a side the book does not show whole — fractions, null in no sample —, and the
///     depth of the bids and asks in the bands of 0.25, 0.5, 1, 2 and 5 % in USDT, null past the reach of the side.
/// </summary>
public sealed record BookCandleResponse(
    long Time,
    int Samples,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Spread,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? BuySlippage,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? SellSlippage,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? BidReach,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? AskReach,
    IReadOnlyList<BookDepthResponse> Bands);

/// <summary>
///     The depth of a band of <see cref="Percent" /> % from the mid: the bids and the asks in USDT, null past the reach of the
///     side.
/// </summary>
public sealed record BookDepthResponse(
    double Percent,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Bid,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Ask);

/// <summary>
///     The walls of a page of the chart of a pair (change add-pair-order-book, spec pair-indicators «Стены стакана на
///     графике»): the threshold of a wall of the pair in USDT, null without one, and the walls to draw, the 300 largest.
/// </summary>
public sealed record PairChartWallsResponse(
    string Symbol,
    string Timeframe,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? WallThreshold,
    IReadOnlyList<ChartWallResponse> Walls);

/// <summary>
///     A wall on the chart: the open of the candle it started in and of the candle it ended in, in milliseconds, null while it
///     stands, and the wall itself.
/// </summary>
public sealed record ChartWallResponse(long Time, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? Until, BookWallResponse Wall);

/// <summary>
///     The map of the book of a page of the chart of a pair (change add-pair-order-book, spec pair-indicators «Карта стакана
///     на графике»): the step of its rows — row <c>n</c> holds the prices from (1 + step) to the power of <c>n</c> —, how
///     many days the service keeps the columns of the timeframe, and a column a closed candle with columns.
/// </summary>
public sealed record PairChartBookMapResponse(string Symbol, string Timeframe, double Step, int KeptDays, IReadOnlyList<MapColumnResponse> Columns);

/// <summary>
///     A column of the map: the open of its candle in milliseconds and what the levels of each side were worth on average in
///     each row in whole USDT, the rows up from <see cref="BidFrom" /> and <see cref="AskFrom" />.
/// </summary>
public sealed record MapColumnResponse(long Time, int BidFrom, IReadOnlyList<long> Bids, int AskFrom, IReadOnlyList<long> Asks);
