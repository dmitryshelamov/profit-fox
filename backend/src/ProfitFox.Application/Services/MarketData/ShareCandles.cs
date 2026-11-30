using System.Globalization;

using ProfitFox.Domain.Services.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Services.MarketData;

/// <summary>
///     The candles of a share in the windows of the trading calendar (change add-moex-shares, design.md, decision 6; spec
///     market-history «Свечи акции в истории»), assembled from the candles of the market-data service. For each day the
///     longest interval of the service that divides the timeframe and both bounds of the main session counted from midnight
///     UTC is read: at <c>10:00–19:00</c> Moscow the candles of <c>1h</c>, <c>4h</c> and <c>1d</c> come from hourly ones,
///     <c>15m</c> from <c>15m</c>, <c>5m</c> from <c>5m</c>; at <c>10:00–18:50</c> from <c>5m</c>. A candle of the service
///     lies whole in the session then. A window gives a candle only when it is covered whole and has a candle with trades;
///     its prices, volume, buy volume and turnover are those of its candles with trades, as a candle built from minutes has
///     them: the service and the bench sum the turnover of minutes alike. The candle closes at the end of its window.
///     <para>
///         The prognosis, the preview and the chart read it alike, so a candle of a share is one and the same everywhere.
///         The candles of the service are what is read and hashed; the assembled ones are not kept.
///     </para>
/// </summary>
public static class ShareCandles
{
    /// <summary>
    ///     The intervals of the service the candles of a share are assembled from, the longest first. The service builds its
    ///     <c>1d</c> in the day of UTC, which never fits the session.
    /// </summary>
    public static readonly IReadOnlyList<TimeSpan> ServiceIntervals =
        [TimeSpan.FromHours(4), TimeSpan.FromHours(1), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1)];

    /// <summary>
    ///     Reads the window from the service.
    /// </summary>
    public delegate Task<HistoryRead<HistoryCandle>> Source(TimeSpan interval, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation);

    /// <summary>
    ///     The longest interval of the service that divides <paramref name="timeframe" /> and the start of the session and the
    ///     end of its closing auction, both counted from midnight UTC.
    /// </summary>
    public static TimeSpan SourceInterval(MainSession session, TimeSpan timeframe)
    {
        foreach (TimeSpan interval in ServiceIntervals)
        {
            if (timeframe.Ticks % interval.Ticks == 0 && session.Start.UtcTicks % interval.Ticks == 0 && session.ClosingAuctionEnd.UtcTicks % interval.Ticks == 0)
            {
                return interval;
            }
        }

        return TimeSpan.FromMinutes(1);
    }

    /// <summary>
    ///     What is read for the windows of <paramref name="timeframe" /> in [<paramref name="from" />, <paramref name="to" />):
    ///     runs of trading days with one interval, each from the open of its first window to the close of its last.
    /// </summary>
    public static IReadOnlyList<SourceRead> Reads(TradingCalendar calendar, TimeSpan timeframe, DateTimeOffset from, DateTimeOffset to)
    {
        List<SourceRead> reads = [];
        foreach (TradingDay day in calendar.Days)
        {
            if (day.Session is not { } session)
            {
                continue;
            }

            IReadOnlyList<TimeRange> windows = [.. calendar.Windows(day.Date, timeframe).Where(window => window.From >= from && window.Until <= to)];
            if (windows.Count == 0)
            {
                continue;
            }

            TimeSpan interval = SourceInterval(session, timeframe);
            if (reads.Count > 0 && reads[^1].Interval == interval)
            {
                reads[^1] = reads[^1] with { To = windows[^1].Until };
            }
            else
            {
                reads.Add(new SourceRead(interval, windows[0].From, windows[^1].Until));
            }
        }

        return reads;
    }

    /// <summary>
    ///     The candles of the share of <paramref name="timeframe" /> in the windows of the calendar that lie whole in
    ///     [<paramref name="from" />, <paramref name="to" />), oldest first, read from <paramref name="source" />. The coverage
    ///     is that of the reads within the days the calendar knows.
    /// </summary>
    public static async Task<HistoryRead<HistoryCandle>> Read(
        TradingCalendar calendar,
        TimeSpan timeframe,
        DateTimeOffset from,
        DateTimeOffset to,
        Source source,
        CancellationToken cancellation)
    {
        List<(SourceRead Span, HistoryRead<HistoryCandle> Read)> reads = [];
        foreach (SourceRead span in Reads(calendar, timeframe, from, to))
        {
            reads.Add((span, await source(span.Interval, span.From, span.To, cancellation)));
        }

        return Assemble(calendar, timeframe, from, to, reads);
    }

    /// <summary>
    ///     The candles of the windows from what was read for them.
    /// </summary>
    public static HistoryRead<HistoryCandle> Assemble(
        TradingCalendar calendar,
        TimeSpan timeframe,
        DateTimeOffset from,
        DateTimeOffset to,
        IReadOnlyList<(SourceRead Span, HistoryRead<HistoryCandle> Read)> reads)
    {
        List<HistoryCandle> candles = [];
        List<TimeRange> coverage = [];
        foreach ((SourceRead span, HistoryRead<HistoryCandle> read) in reads)
        {
            IReadOnlyList<TimeRange> covered = Coverage.Merge(read.Coverage);
            coverage.AddRange(covered);
            HistoryCandle[] items = [.. read.Items.Where(candle => candle.OpenTime >= span.From && candle.OpenTime < span.To).OrderBy(candle => candle.OpenTime)];
            int next = 0;
            foreach (TimeRange window in calendar.Windows(span.From, span.To, timeframe).Where(window => window.From >= from && window.Until <= to))
            {
                while (next < items.Length && items[next].OpenTime < window.From)
                {
                    next++;
                }

                int first = next;
                while (next < items.Length && items[next].OpenTime < window.Until)
                {
                    next++;
                }

                if (covered.Any(range => range.Contains(window.From, window.Until)) && Of(window, items.AsSpan(first, next - first)) is { } candle)
                {
                    candles.Add(candle);
                }
            }
        }

        return new HistoryRead<HistoryCandle>(Known(calendar, Coverage.Merge(coverage)), candles);
    }

    /// <summary>
    ///     The minutes of a share as its data has them (spec trading-calendar «Минуты основной сессии»): only those opened in
    ///     the main session of a day the calendar knows, with the coverage of the read within the known days.
    /// </summary>
    public static HistoryRead<HistoryCandle> Minutes(TradingCalendar calendar, HistoryRead<HistoryCandle> read)
    {
        return new HistoryRead<HistoryCandle>(Known(calendar, Coverage.Merge(read.Coverage)), [.. read.Items.Where(minute => calendar.Contains(minute.OpenTime))]);
    }

    // The candle of a window from its candles of the service: those with trades only; none when there is none.
    private static HistoryCandle? Of(TimeRange window, ReadOnlySpan<HistoryCandle> items)
    {
        HistoryCandle? first = null;
        HistoryCandle? last = null;
        string high = "";
        string low = "";
        decimal highValue = 0;
        decimal lowValue = 0;
        decimal volume = 0;
        decimal? turnover = 0;
        decimal? buyVolume = 0;
        foreach (HistoryCandle item in items)
        {
            if (!item.HasTrades)
            {
                continue;
            }

            decimal itemHigh = Parse(item.High);
            decimal itemLow = Parse(item.Low);
            if (first is null || itemHigh > highValue)
            {
                high = item.High;
                highValue = itemHigh;
            }

            if (first is null || itemLow < lowValue)
            {
                low = item.Low;
                lowValue = itemLow;
            }

            first ??= item;
            last = item;
            volume += Parse(item.Volume);
            turnover = turnover is { } sum && item.Turnover is { } part ? sum + Parse(part) : null;
            buyVolume = buyVolume is { } bought && item.BuyVolume is { } more ? bought + Parse(more) : null;
        }

        if (first is null || last is null)
        {
            return null;
        }

        return new HistoryCandle(window.From, first.Open, high, low, last.Close, Text(volume), turnover is { } total ? Text(total) : null, buyVolume is { } buys ? Text(buys) : null)
        {
            CloseTime = window.Until
        };
    }

    // The coverage within the days the calendar knows: a day it does not know is not covered (spec market-history «Покрытие
    // акции по расписанию»).
    private static IReadOnlyList<TimeRange> Known(TradingCalendar calendar, IReadOnlyList<TimeRange> coverage)
    {
        if (calendar.AlwaysOpen)
        {
            return coverage;
        }

        List<TimeRange> days = [];
        foreach (TradingDay day in calendar.Days)
        {
            var range = new TimeRange(TradingCalendar.MidnightOf(day.Date), TradingCalendar.MidnightOf(day.Date.AddDays(1)));
            if (days.Count > 0 && days[^1].Until == range.From)
            {
                days[^1] = days[^1] with { Until = range.Until };
            }
            else
            {
                days.Add(range);
            }
        }

        List<TimeRange> known = [];
        foreach (TimeRange range in coverage)
        {
            foreach (TimeRange day in days)
            {
                DateTimeOffset start = range.From > day.From ? range.From : day.From;
                DateTimeOffset end = range.Until < day.Until ? range.Until : day.Until;
                if (end > start)
                {
                    known.Add(new TimeRange(start, end));
                }
            }
        }

        return Coverage.Merge(known);
    }

    private static decimal Parse(string text)
    {
        return decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    private static string Text(decimal value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>
///     A read of the candles of the service of one interval in [<see cref="From" />, <see cref="To" />) for the candles of a
///     share.
/// </summary>
public sealed record SourceRead(TimeSpan Interval, DateTimeOffset From, DateTimeOffset To);
