namespace ProfitFox.Presentation.Contracts.Market;

/// <summary>
///     A page of the chart of a pair (spec market-overview «График пары», «OI и фандинг под графиком»): the closed candles of
///     the timeframe and the funding payments with their rates as fractions, all in milliseconds; <see cref="Loading" />
///     while the service loads the history of the pair; <see cref="HistoryEnd" /> when there is no page before this one (a
///     page of a quiet share may be shorter than 500 candles and still have history before it). The open interest is
///     <see cref="PairOpenInterestResponse" />.
/// </summary>
public sealed record PairChartResponse(
    string Symbol,
    string Timeframe,
    bool Loading,
    IReadOnlyList<ChartCandle> Candles,
    IReadOnlyList<ChartPoint> Funding,
    bool HistoryEnd);

/// <summary>
///     The open interest of a page of the chart of a pair (task 19.7): in coins, one candle of open interest a candle of the
///     chart with a point inside, at its open, in milliseconds; <see cref="Loading" /> while the service loads it.
/// </summary>
public sealed record PairOpenInterestResponse(string Symbol, string Timeframe, bool Loading, IReadOnlyList<InterestCandle> OpenInterest);

/// <summary>
///     The open interest of a candle in coins (change redesign-pair-page, spec pair-indicators «OI свечами»): its close as
///     <see cref="Value" /> — what the line of OI draws —, its open at the last point before the candle, its high and low.
/// </summary>
public sealed record InterestCandle(long Time, double Value, double Open, double High, double Low);

/// <summary>
///     The long/short ratio of a page of the chart of a pair (change redesign-pair-page, spec pair-long-short «Доля лонгов по
///     свечам»): the share of the accounts in a long, a fraction, one point a candle at its open, in milliseconds; none for a
///     candle without a point; <see cref="Loading" /> while the service loads it.
/// </summary>
public sealed record PairChartLongShortResponse(string Symbol, string Timeframe, bool Loading, IReadOnlyList<ChartPoint> Points);

/// <summary>
///     A closed candle of the chart of a pair. <see cref="BuyVolume" />: the volume the buyers started, null when the history
///     did not tell it.
/// </summary>
public sealed record ChartCandle(long OpenTime, double Open, double High, double Low, double Close, double Volume, double? BuyVolume);

public sealed record ChartPoint(long Time, double Value);

/// <summary>
///     A live candle of the page of a pair (spec market-overview «Живая свеча»), sent by the stream.
/// </summary>
public sealed record LiveCandleResponse(long OpenTime, double Open, double High, double Low, double Close, double Volume, bool Closed, long UpdatedAt);
