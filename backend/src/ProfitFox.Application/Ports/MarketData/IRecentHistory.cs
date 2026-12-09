using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Ports.MarketData;

/// <summary>
///     Recent history of a pair, the current day included (change add-ideas-and-market, design.md, decisions 4 and 9): the
///     closed candles of a timeframe, the funding payments and the points of open interest, from the REST of the market-data
///     service. It warms the graphs of the scanner up and draws the chart of the page of a pair; unlike
///     <see cref="IHistorySource" />, it does not wait for computed days.
/// </summary>
public interface IRecentHistory
{
    /// <summary>
    ///     At most <paramref name="limit" /> closed candles of <paramref name="interval" /> closed by
    ///     <paramref name="before" />, the newest ones, oldest first; more than one answer of the service holds (1000) are read
    ///     in several.
    /// </summary>
    /// <exception cref="Exceptions.HistoryUnavailableException">The service did not answer.</exception>
    Task<RecentRead<HistoryCandle>> Candles(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation);

    /// <summary>
    ///     The last <paramref name="limit" /> closed candles of a share of <paramref name="interval" /> closed by
    ///     <paramref name="before" />, oldest first, the current day included (change add-moex-shares, design.md, decision 11;
    ///     spec market-history «Число свечей акции»): the window is counted back by <paramref name="calendar" /> in
    ///     <paramref name="limit" /> windows of the main session, not in wall time, and the candles are assembled from those
    ///     of the service (<see cref="Services.MarketData.ShareCandles" />). A shorter history gives what it holds and tells
    ///     how many are <see cref="RecentRead{T}.Missing" /> at its start; a window the service does not cover after a covered
    ///     one — the fresh edge, a hole — has no candle and is not missing; nor are the earliest windows left uncovered when
    ///     the <paramref name="limit" /> windows before them are covered somewhere — a hole, whose earlier candles fill the
    ///     page (spec market-history «Недостающие свечи акции»).
    /// </summary>
    /// <exception cref="Exceptions.HistoryUnavailableException">The service did not answer.</exception>
    Task<RecentRead<HistoryCandle>> ShareCandles(string instrumentId, TradingCalendar calendar, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation);

    /// <summary>
    ///     The funding payments at times in [<paramref name="from" />, <paramref name="to" />), oldest first.
    /// </summary>
    /// <exception cref="Exceptions.HistoryUnavailableException">The service did not answer.</exception>
    Task<RecentRead<HistoryPayment>> Funding(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation);

    /// <summary>
    ///     At most <paramref name="limit" /> points of open interest, one per <paramref name="interval" />, before
    ///     <paramref name="before" />, oldest first. With <paramref name="steps" />, each attempt of the read runs under the
    ///     limit of the page of a pair (task 23.2).
    /// </summary>
    /// <exception cref="Exceptions.HistoryUnavailableException">The service did not answer.</exception>
    /// <exception cref="Exceptions.ReadTimedOutException">An attempt did not end within the limit of <paramref name="steps" />.</exception>
    Task<RecentRead<OpenInterestPoint>> OpenInterest(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation, IReadSteps? steps = null);

    /// <summary>
    ///     The last point of open interest of each of the <paramref name="count" /> intervals of <paramref name="interval" />
    ///     before <paramref name="before" />, with its own time, oldest first; an interval without a point has none (change
    ///     add-idea-score, design.md, decision 6). More than 1000 intervals are read in several windows, as the candles.
    /// </summary>
    /// <exception cref="Exceptions.HistoryUnavailableException">The service did not answer.</exception>
    /// <exception cref="Exceptions.ReadTimedOutException">An attempt did not end within the limit of <paramref name="steps" />.</exception>
    Task<RecentRead<OpenInterestPoint>> OpenInterestPoints(string instrumentId, TimeSpan interval, DateTimeOffset before, int count, CancellationToken cancellation, IReadSteps? steps = null);

    /// <summary>
    ///     The points of the long/short ratio of the pair at times in [<paramref name="from" />, <paramref name="to" />), one
    ///     every five minutes, oldest first (change redesign-pair-page, design.md, decision 3): the days before the current UTC
    ///     day from the stored history, the current day from the REST, as the open interest. A pair the exchange tells no
    ///     ratio of has none. With <paramref name="steps" />, each attempt of the read runs under the limit of the page.
    /// </summary>
    /// <exception cref="Exceptions.HistoryUnavailableException">The service did not answer.</exception>
    /// <exception cref="Exceptions.ReadTimedOutException">An attempt did not end within the limit of <paramref name="steps" />.</exception>
    Task<RecentRead<LongShortPoint>> LongShortPoints(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null);

    /// <summary>
    ///     The open interest of the <paramref name="limit" /> intervals of <paramref name="interval" /> before
    ///     <paramref name="before" /> as candles, oldest first (change redesign-pair-page, spec pair-indicators «OI свечами»):
    ///     built from the points of 5 minutes by <see cref="Services.Market.OpenInterestCandles" />; an interval without a
    ///     point inside has none. With <paramref name="steps" />, each attempt of the read runs under the limit of the page.
    /// </summary>
    /// <exception cref="Exceptions.HistoryUnavailableException">The service did not answer.</exception>
    /// <exception cref="Exceptions.ReadTimedOutException">An attempt did not end within the limit of <paramref name="steps" />.</exception>
    Task<RecentRead<OpenInterestCandle>> OpenInterestCandles(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation, IReadSteps? steps = null)
    {
        throw new NotSupportedException("This recent history does not read the open interest as candles.");
    }

    /// <summary>
    ///     The rate of the next funding payment by <paramref name="interval" /> (<c>5m</c> to <c>1d</c>) at intervals opened
    ///     in [<paramref name="from" />, <paramref name="to" />), oldest first: the last point of each interval at its open
    ///     (design.md, decision 3). An interval without a point has none. With <paramref name="steps" />, the read runs under
    ///     the limit of the page.
    /// </summary>
    /// <exception cref="Exceptions.HistoryUnavailableException">The service did not answer.</exception>
    /// <exception cref="Exceptions.ReadTimedOutException">The read did not end within the limit of <paramref name="steps" />.</exception>
    Task<RecentRead<FundingRatePoint>> FundingRates(string instrumentId, TimeSpan interval, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
    {
        throw new NotSupportedException("This recent history does not read the funding rate.");
    }

    /// <summary>
    ///     The liquidations of the pair by minute at minutes opened in [<paramref name="from" />, <paramref name="to" />),
    ///     oldest first, the bounds on whole minutes (change redesign-pair-page, spec pair-liquidations «Ликвидации в окне»).
    ///     The service keeps only minutes with a record: a minute without liquidations has none. With
    ///     <paramref name="steps" />, the read runs under the limit of the page.
    /// </summary>
    /// <exception cref="Exceptions.HistoryUnavailableException">The service did not answer.</exception>
    /// <exception cref="Exceptions.ReadTimedOutException">The read did not end within the limit of <paramref name="steps" />.</exception>
    Task<RecentRead<LiquidationSum>> LiquidationMinutes(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
    {
        throw new NotSupportedException("This recent history does not read liquidations.");
    }

    /// <summary>
    ///     The sums of the liquidations of the pair by <paramref name="interval" /> (<c>5m</c>, <c>15m</c>, <c>1h</c>,
    ///     <c>4h</c>, <c>1d</c>) at intervals opened in [<paramref name="from" />, <paramref name="to" />), oldest first,
    ///     the bounds on the starts of the intervals in UTC (design.md, decision 3; spec pair-liquidations «Ликвидации по
    ///     свечам»). An interval without a stored minute has none; one with a minute heard not wholly is not
    ///     <see cref="LiquidationSum.Valid" />. With <paramref name="steps" />, the read runs under the limit of the page.
    /// </summary>
    /// <exception cref="Exceptions.HistoryUnavailableException">The service did not answer.</exception>
    /// <exception cref="Exceptions.ReadTimedOutException">The read did not end within the limit of <paramref name="steps" />.</exception>
    Task<RecentRead<LiquidationSum>> LiquidationSums(string instrumentId, TimeSpan interval, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
    {
        throw new NotSupportedException("This recent history does not read liquidations.");
    }
}
