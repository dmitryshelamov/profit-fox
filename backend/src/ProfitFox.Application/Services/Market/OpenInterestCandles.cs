using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Services.Market;

/// <summary>
///     The open interest as candles (change redesign-pair-page, spec pair-indicators «OI свечами»): a candle of an interval
///     opens at the last point before it, closes at the last point inside it, and its high and low are over the open and the
///     points inside. An interval without a point inside has no candle; at the start of the history, with no point before
///     it, a candle opens at its first point inside.
/// </summary>
public static class OpenInterestCandles
{
    /// <summary>
    ///     The candles of the intervals of <paramref name="interval" /> from <paramref name="from" /> that have a point inside,
    ///     oldest first; the points before <paramref name="from" /> only open the first candle.
    /// </summary>
    public static IReadOnlyList<OpenInterestCandle> Of(IEnumerable<OpenInterestPoint> points, TimeSpan interval, DateTimeOffset from)
    {
        List<OpenInterestCandle> candles = [];
        decimal? before = null;
        foreach (IGrouping<DateTimeOffset, OpenInterestPoint> inside in points.OrderBy(point => point.Time).GroupBy(point => Floor(point.Time, interval)))
        {
            List<OpenInterestPoint> sorted = [.. inside];
            if (inside.Key >= from)
            {
                decimal open = before ?? sorted[0].Value;
                candles.Add(new OpenInterestCandle(
                    inside.Key,
                    open,
                    Math.Max(open, sorted.Max(point => point.Value)),
                    Math.Min(open, sorted.Min(point => point.Value)),
                    sorted[^1].Value));
            }

            before = sorted[^1].Value;
        }

        return candles;
    }

    private static DateTimeOffset Floor(DateTimeOffset moment, TimeSpan interval)
    {
        return new DateTimeOffset(moment.UtcTicks - (moment.UtcTicks % interval.Ticks), TimeSpan.Zero);
    }
}
