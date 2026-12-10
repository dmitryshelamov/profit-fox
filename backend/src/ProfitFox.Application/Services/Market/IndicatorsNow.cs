using FacioQuo.Stock.Indicators;

using ProfitFox.Domain.ValueObjects.Execution;
using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Services.Market;

/// <summary>
///     A side of a key level: the high or the low of a term.
/// </summary>
public enum LevelSide
{
    High,
    Low
}

/// <summary>
///     The term a level is the high or the low of, in days: 1, 7 or 30.
/// </summary>
public sealed record LevelMark(LevelSide Side, int Days);

/// <summary>
///     A key level: its price, its distance from the price now as a fraction, and the highs and lows it is — one price may
///     be the high of 7 and of 30 days.
/// </summary>
public sealed record KeyLevel(decimal Price, decimal Distance, IReadOnlyList<LevelMark> Marks);

/// <summary>
///     The order of the price and the daily SMA 50 and SMA 200.
/// </summary>
public enum SmaOrder
{
    /// <summary>
    ///     The price over SMA 50 over SMA 200: «восходящий».
    /// </summary>
    Rising,

    /// <summary>
    ///     The price under SMA 50 under SMA 200: «нисходящий».
    /// </summary>
    Falling,

    /// <summary>
    ///     Any other: «смешанный».
    /// </summary>
    Mixed
}

/// <summary>
///     The place of the current daily RSI in its year: the share of the values of the days before it that are below it, a
///     fraction — one over all of them, zero over none —, how many such days there were and how many make a year: 365, 252
///     trading days for a share.
/// </summary>
public sealed record RsiPlace(decimal Share, int Days, int Year)
{
    /// <summary>
    ///     The whole percent of the share, rounded down by whole numbers (closing review of group 11: the double of the
    ///     browser floored 29 of 100 to 28).
    /// </summary>
    public int Percent { get; init; }
}

/// <summary>
///     The key levels and «Индикаторы сейчас» of a pair counted from its candles (change redesign-pair-page, spec
///     pair-summary; design.md, decision 9): pure functions of the closed candles of 1h and 1d, of those of <c>BTCUSDT</c>
///     and of the daily points of open interest. An empty value is null.
/// </summary>
public static class IndicatorsNow
{
    /// <summary>
    ///     The period of RSI.
    /// </summary>
    public const int RsiPeriod = 14;

    /// <summary>
    ///     The fewest hours both pairs have a change of for their correlation and beta.
    /// </summary>
    public const int CommonHours = 240;

    private static readonly int[] Terms = [1, 7, 30];
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    /// <summary>
    ///     The highs and lows of 1, 7 and 30 days of the closed hourly candles (spec «Ключевые уровни по свечам»), from the
    ///     highest down, with their distance from <paramref name="price" />; one price that is several of them is one level with
    ///     all of them. A term the history of the pair does not cover — a pair younger than it — has none: the history starts
    ///     at <paramref name="since" />, the open of its first daily candle, or at the first hour without it, since an hour
    ///     without trades has no candle.
    /// </summary>
    public static IReadOnlyList<KeyLevel> Levels(IReadOnlyList<ClosedCandle> hours, decimal price, DateTimeOffset? since = null)
    {
        if (hours.Count == 0 || price <= 0)
        {
            return [];
        }

        DateTimeOffset end = hours[^1].CloseTime;
        List<(decimal Price, LevelMark Mark)> marks = [];
        foreach (int days in Terms)
        {
            DateTimeOffset start = end - (days * Day);
            if ((since ?? hours[0].OpenTime) > start)
            {
                continue;
            }

            List<ClosedCandle> term = [.. hours.Where(candle => candle.OpenTime >= start)];
            marks.Add((term.Max(candle => candle.High), new LevelMark(LevelSide.High, days)));
            marks.Add((term.Min(candle => candle.Low), new LevelMark(LevelSide.Low, days)));
        }

        return
        [
            .. marks.GroupBy(mark => mark.Price)
                .OrderByDescending(level => level.Key)
                .Select(level => new KeyLevel(level.Key, (level.Key / price) - 1, [.. level.Select(mark => mark.Mark).OrderBy(mark => mark.Days)]))
        ];
    }

    /// <summary>
    ///     RSI of the closes, smoothed by Wilder — the list of the package the node <c>rsi</c> counts with —, the last value;
    ///     null for fewer than <paramref name="period" /> + 1 closes.
    /// </summary>
    public static decimal? Rsi(IReadOnlyList<decimal> closes, int period = RsiPeriod)
    {
        if (closes.Count <= period)
        {
            return null;
        }

        var list = new RsiList(period);
        DateTime time = DateTime.UnixEpoch;
        foreach (decimal close in closes)
        {
            list.Add(time, (double)close);
            time = time.AddMinutes(1);
        }

        // As the node gives it: the double of the package as a decimal, none when it is not finite.
        return list.Count > 0 && list[^1].Rsi is { } rsi && double.IsFinite(rsi) ? (decimal)rsi : null;
    }

    /// <summary>
    ///     The RSI of every close the period allows, as the node gives them, oldest first; the last one is that of
    ///     <see cref="Rsi" />.
    /// </summary>
    public static IReadOnlyList<decimal> RsiSeries(IReadOnlyList<decimal> closes, int period = RsiPeriod)
    {
        if (closes.Count <= period)
        {
            return [];
        }

        var list = new RsiList(period);
        DateTime time = DateTime.UnixEpoch;
        foreach (decimal close in closes)
        {
            list.Add(time, (double)close);
            time = time.AddMinutes(1);
        }

        List<decimal> series = [];
        for (int index = 0; index < list.Count; index++)
        {
            if (list[index].Rsi is { } rsi && double.IsFinite(rsi))
            {
                series.Add((decimal)rsi);
            }
        }

        return series;
    }

    /// <summary>
    ///     The share of the values of the <paramref name="year" /> days before the last one that are below the last one, and
    ///     how many there were (spec pair-summary «Место дневного RSI за год»; review of group 11: the current value is not
    ///     among them, so that over all of them is a share of one); null for fewer than 30.
    /// </summary>
    public static RsiPlace? Place(IReadOnlyList<decimal> values, int year = 365)
    {
        if (values.Count == 0)
        {
            return null;
        }

        decimal current = values[^1];
        IReadOnlyList<decimal> before = [.. values.Take(values.Count - 1).TakeLast(year)];
        int below = before.Count(value => value < current);
        return before.Count < 30 ? null : new RsiPlace((decimal)below / before.Count, before.Count, year) { Percent = below * 100 / before.Count };
    }

    /// <summary>
    ///     The candles of 4 hours of the hourly ones, from 00:00 UTC: the high and the low of their hours, the close of the last
    ///     one; the last candle as far as it went.
    /// </summary>
    public static IReadOnlyList<ClosedCandle> FourHours(IReadOnlyList<ClosedCandle> hours)
    {
        return Grouped(hours, candle => Floor(candle.OpenTime, TimeSpan.FromHours(4)), TimeSpan.FromHours(4));
    }

    /// <summary>
    ///     The candles of a week of the daily ones, from Monday UTC; the last week as far as it went.
    /// </summary>
    public static IReadOnlyList<ClosedCandle> Weeks(IReadOnlyList<ClosedCandle> days)
    {
        return Grouped(days, candle => Monday(candle.OpenTime), TimeSpan.FromDays(7));
    }

    /// <summary>
    ///     The mean of the last <paramref name="period" /> closes; null for fewer.
    /// </summary>
    public static decimal? Sma(IReadOnlyList<decimal> closes, int period)
    {
        return closes.Count < period ? null : closes.Skip(closes.Count - period).Average();
    }

    /// <summary>
    ///     The order of the price and the averages; null without one of them.
    /// </summary>
    public static SmaOrder? Order(decimal price, decimal? sma50, decimal? sma200)
    {
        if (sma50 is not { } fifty || sma200 is not { } twoHundred)
        {
            return null;
        }

        return price > fifty && fifty > twoHundred ? SmaOrder.Rising : price < fifty && fifty < twoHundred ? SmaOrder.Falling : SmaOrder.Mixed;
    }

    /// <summary>
    ///     The change of the close of the last candle from that of the last candle closed no later than
    ///     <paramref name="term" /> before it, a fraction; null without one.
    /// </summary>
    public static decimal? Change(IReadOnlyList<ClosedCandle> candles, TimeSpan term)
    {
        if (candles.Count == 0)
        {
            return null;
        }

        DateTimeOffset start = candles[^1].CloseTime - term;
        ClosedCandle? before = candles.LastOrDefault(candle => candle.CloseTime <= start);
        return before is { Close: > 0 } ? (candles[^1].Close / before.Close) - 1 : null;
    }

    /// <summary>
    ///     The change of the pair less that of <c>BTCUSDT</c> over <paramref name="term" />, a fraction, both over one span
    ///     (review of group 8): up to the last hour both have, from the close <paramref name="term" /> before it; null without
    ///     one of them.
    /// </summary>
    public static decimal? ChangeAgainst(IReadOnlyList<ClosedCandle> pair, IReadOnlyList<ClosedCandle> btc, TimeSpan term)
    {
        if (pair.Count == 0 || btc.Count == 0)
        {
            return null;
        }

        DateTimeOffset end = pair[^1].CloseTime < btc[^1].CloseTime ? pair[^1].CloseTime : btc[^1].CloseTime;
        decimal? pairChange = Change([.. pair.Where(candle => candle.CloseTime <= end)], term);
        decimal? btcChange = Change([.. btc.Where(candle => candle.CloseTime <= end)], term);
        return pairChange is { } a && btcChange is { } b ? a - b : null;
    }

    /// <summary>
    ///     The correlation and the beta of the hourly changes of a pair to those of <c>BTCUSDT</c> (spec «Пара против BTC»):
    ///     over the hours both have a change of — a candle and the one an hour before —; null for fewer than
    ///     <see cref="CommonHours" />.
    /// </summary>
    public static (decimal? Correlation, decimal? Beta) AgainstBtc(IReadOnlyList<ClosedCandle> pairHours, IReadOnlyList<ClosedCandle> btcHours)
    {
        Dictionary<DateTimeOffset, double> btc = HourlyChanges(btcHours);
        List<(double Pair, double Btc)> common = [.. HourlyChanges(pairHours).Where(change => btc.ContainsKey(change.Key)).Select(change => (change.Value, btc[change.Key]))];
        if (common.Count < CommonHours)
        {
            return (null, null);
        }

        double pairMean = common.Average(change => change.Pair);
        double btcMean = common.Average(change => change.Btc);
        double covariance = common.Sum(change => (change.Pair - pairMean) * (change.Btc - btcMean));
        double pairSpread = common.Sum(change => Math.Pow(change.Pair - pairMean, 2));
        double btcSpread = common.Sum(change => Math.Pow(change.Btc - btcMean, 2));
        if (pairSpread == 0 || btcSpread == 0)
        {
            return (null, null);
        }

        return ((decimal)(covariance / Math.Sqrt(pairSpread * btcSpread)), (decimal)(covariance / btcSpread));
    }

    /// <summary>
    ///     The volatility of a year: the standard deviation of the daily changes of the last 30 days, of the population, times
    ///     the root of the days of a year — 365, 252 trading days for a share (spec pair-summary «Волатильность годовых»); null
    ///     for fewer than 30 changes.
    /// </summary>
    public static decimal? Volatility(IReadOnlyList<ClosedCandle> days, int year = 365)
    {
        List<double> changes = [];
        for (int index = Math.Max(1, days.Count - 30); index < days.Count; index++)
        {
            if (days[index - 1].Close > 0)
            {
                changes.Add((double)((days[index].Close / days[index - 1].Close) - 1));
            }
        }

        if (changes.Count < 30)
        {
            return null;
        }

        // A rate of a year (change redesign-pair-page, decision 13): the deviation of a day times √365.
        double mean = changes.Average();
        return (decimal)(Math.Sqrt(changes.Sum(change => Math.Pow(change - mean, 2)) / changes.Count) * Math.Sqrt(year));
    }

    /// <summary>
    ///     The share of the daily values of open interest of the year the current one is over (spec «Место OI за год»): the
    ///     last point is the current one, those before it the daily values; null for fewer than 30 of them.
    /// </summary>
    public static decimal? InterestPlace(IReadOnlyList<OpenInterestPoint> days)
    {
        if (days.Count < 31)
        {
            return null;
        }

        decimal current = days[^1].Value;
        IReadOnlyList<OpenInterestPoint> year = [.. days.Take(days.Count - 1).TakeLast(365)];
        return (decimal)year.Count(point => point.Value < current) / year.Count;
    }

    // The change of every hour that has the candle an hour before it.
    private static Dictionary<DateTimeOffset, double> HourlyChanges(IReadOnlyList<ClosedCandle> hours)
    {
        Dictionary<DateTimeOffset, double> changes = [];
        for (int index = 1; index < hours.Count; index++)
        {
            if (hours[index].OpenTime - hours[index - 1].OpenTime == Hour && hours[index - 1].Close > 0)
            {
                changes[hours[index].OpenTime] = (double)((hours[index].Close / hours[index - 1].Close) - 1);
            }
        }

        return changes;
    }

    private static List<ClosedCandle> Grouped(IReadOnlyList<ClosedCandle> candles, Func<ClosedCandle, DateTimeOffset> open, TimeSpan length)
    {
        return
        [
            .. candles.GroupBy(open)
                .OrderBy(group => group.Key)
                .Select(group =>
                {
                    List<ClosedCandle> part = [.. group.OrderBy(candle => candle.OpenTime)];
                    return new ClosedCandle(group.Key, group.Key + length, part[0].Open, part.Max(candle => candle.High), part.Min(candle => candle.Low), part[^1].Close, part.Sum(candle => candle.Volume));
                })
        ];
    }

    private static DateTimeOffset Floor(DateTimeOffset time, TimeSpan interval)
    {
        return new DateTimeOffset(time.UtcTicks - (time.UtcTicks % interval.Ticks), TimeSpan.Zero);
    }

    private static DateTimeOffset Monday(DateTimeOffset time)
    {
        DateTimeOffset day = Floor(time, Day);
        int back = ((int)day.DayOfWeek + 6) % 7;
        return day - (back * Day);
    }
}
