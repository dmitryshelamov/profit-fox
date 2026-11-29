using System.Globalization;

using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Domain.Services.Runs;

/// <summary>
///     The minute path of a span from what history gave: prices of the minutes with candles, NaN for covered minutes
///     without one, unknown outside the coverage; funding payments of the pair with the covered part of funding around the
///     span. The path of a share (change add-moex-shares, design.md, decision 4) stays dense in wall time: a minute outside
///     the main session of a day its calendar knows is a covered minute without trades, as a quiet minute of a pair, so only
///     the minutes of the session are judged by the coverage; a minute of a day the calendar does not know is not covered,
///     and a candle outside the session is not on the path.
/// </summary>
public static class MinutePaths
{
    public static MinutePath Build(
        DateTimeOffset from,
        DateTimeOffset to,
        HistoryRead<HistoryCandle> minutes,
        HistoryRead<HistoryPayment> funding,
        TradingCalendar? calendar = null)
    {
        int length = (int)((to - from).Ticks / TimeSpan.TicksPerMinute);
        var open = new double[length];
        var high = new double[length];
        var low = new double[length];
        var close = new double[length];
        var covered = new bool[length];
        Array.Fill(open, double.NaN);
        Array.Fill(high, double.NaN);
        Array.Fill(low, double.NaN);
        Array.Fill(close, double.NaN);
        foreach (TimeRange range in minutes.Coverage)
        {
            int first = Math.Max(0, Index(from, range.From));
            int last = Math.Min(length, Index(from, range.Until));
            for (int minute = first; minute < last; minute++)
            {
                covered[minute] = true;
            }
        }

        if (calendar is { AlwaysOpen: false })
        {
            for (int minute = 0; minute < length; minute++)
            {
                DateTimeOffset moment = from + TimeSpan.FromTicks(TimeSpan.TicksPerMinute * minute);
                covered[minute] = calendar.Knows(TradingCalendar.DayOf(moment)) && (covered[minute] || !calendar.Contains(moment));
            }
        }

        foreach (HistoryCandle candle in minutes.Items)
        {
            int minute = Index(from, candle.OpenTime);
            if (minute >= 0 && minute < length && (calendar is null || calendar.Contains(candle.OpenTime)))
            {
                open[minute] = Parse(candle.Open);
                high[minute] = Parse(candle.High);
                low[minute] = Parse(candle.Low);
                close[minute] = Parse(candle.Close);
            }
        }

        // The known part of funding is the covered range the span starts in; without one every trade is left out on funding.
        TimeRange known = funding.Coverage.FirstOrDefault(range => range.From <= from && from < range.Until, new TimeRange(from, from));
        (DateTimeOffset, double)[] payments = [.. funding.Items.Select(payment => (payment.Time, Parse(payment.Rate)))];
        return new MinutePath(from, open, high, low, close, covered, payments, known.From, known.Until);
    }

    private static int Index(DateTimeOffset from, DateTimeOffset time)
    {
        return (int)((time - from).Ticks / TimeSpan.TicksPerMinute);
    }

    private static double Parse(string text)
    {
        return double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
