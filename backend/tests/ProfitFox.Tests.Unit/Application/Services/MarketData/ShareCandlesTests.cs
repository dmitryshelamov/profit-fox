using System.Globalization;

using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

namespace ProfitFox.Tests.Unit.Application.Services.MarketData;

/// <summary>
///     Change add-moex-shares, task 4.1: spec market-history «Свечи акции в истории» — the candles of a share assembled in
///     the windows of the trading calendar from the candles of the service, the same as assembled from the minutes of their
///     windows, on every timeframe and on a day of the former hours.
/// </summary>
public sealed class ShareCandlesTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private static readonly TimeSpan FourHours = TimeSpan.FromHours(4);

    [Test]
    public async Task The_candle_of_4h_at_10_00_is_assembled_from_the_hourly_candles_and_equals_the_minutes_of_its_window()
    {
        Minute[] minutes = Minutes(Monday, Monday.AddDays(1), seed: 1);
        TradingCalendar calendar = Calendar(Monday, Monday.AddDays(1));
        var service = new Service(minutes);

        HistoryRead<HistoryCandle> read = await ShareCandles.Read(calendar, FourHours, Msk(Monday, 0), Msk(Monday.AddDays(1), 0), service.Read, CancellationToken.None);

        Assert.That(service.Intervals, Is.EqualTo(new[] { Hour }), "the session 10:00–19:00 is on the hour");
        HistoryCandle first = read.Items[0];
        Assert.That(first.OpenTime, Is.EqualTo(Msk(Monday, 10)));
        Assert.That(first.CloseTime, Is.EqualTo(Msk(Monday, 14)));
        Assert.That(Values(first), Is.EqualTo(Values(FromMinutes(minutes, Msk(Monday, 10), Msk(Monday, 14))!)));
        Assert.That(read.Items.Select(candle => (candle.OpenTime, candle.CloseTime)), Is.EqualTo(new[]
        {
            (Msk(Monday, 10), (DateTimeOffset?)Msk(Monday, 14)),
            (Msk(Monday, 14), (DateTimeOffset?)Msk(Monday, 18)),
            (Msk(Monday, 18), (DateTimeOffset?)Msk(Monday, 19))
        }));
    }

    [Test]
    public async Task An_hourly_candle_of_the_evening_is_in_no_candle_of_the_share()
    {
        Minute[] minutes = Minutes(Monday, Monday.AddDays(1), seed: 2);
        var service = new Service(minutes);

        HistoryRead<HistoryCandle> read = await ShareCandles.Read(Calendar(Monday, Monday.AddDays(1)), Hour, Msk(Monday, 0), Msk(Monday.AddDays(1), 0), service.Read, CancellationToken.None);

        Assert.That(read.Items.Select(candle => candle.OpenTime), Has.None.EqualTo(Msk(Monday, 20)));
        Assert.That(read.Items, Has.Count.EqualTo(9));
        Assert.That(read.Items[^1].OpenTime, Is.EqualTo(Msk(Monday, 18)));
    }

    [Test]
    public async Task A_day_of_the_former_hours_is_assembled_from_5m_and_its_tail_of_4h_ends_at_18_50()
    {
        var day = new DateOnly(2026, 3, 20);
        Minute[] minutes = Minutes(day, day.AddDays(1), seed: 3);
        var calendar = new TradingCalendar([Session(day, "10:00", "18:40", "18:50")]);
        var service = new Service(minutes);

        HistoryRead<HistoryCandle> read = await ShareCandles.Read(calendar, FourHours, Msk(day, 0), Msk(day.AddDays(1), 0), service.Read, CancellationToken.None);

        Assert.That(service.Intervals, Is.EqualTo(new[] { TimeSpan.FromMinutes(5) }), "18:50 is not on 15 minutes from midnight UTC");
        HistoryCandle tail = read.Items[^1];
        Assert.That((tail.OpenTime, tail.CloseTime), Is.EqualTo((Msk(day, 18), (DateTimeOffset?)Msk(day, 18, 50))));
        Assert.That(Values(tail), Is.EqualTo(Values(FromMinutes(minutes, Msk(day, 18), Msk(day, 18, 50))!)));
    }

    [Test]
    public async Task A_window_partly_outside_the_coverage_gives_no_candle()
    {
        Minute[] minutes = Minutes(Monday, Monday.AddDays(1), seed: 4);
        var service = new Service(minutes) { CoveredFrom = Msk(Monday, 12) };

        HistoryRead<HistoryCandle> read = await ShareCandles.Read(Calendar(Monday, Monday.AddDays(1)), FourHours, Msk(Monday, 0), Msk(Monday.AddDays(1), 0), service.Read, CancellationToken.None);

        Assert.That(read.Items.Select(candle => candle.OpenTime), Is.EqualTo(new[] { Msk(Monday, 14), Msk(Monday, 18) }), "the window 10–14 is half outside");
    }

    [Test]
    public async Task A_day_the_calendar_does_not_know_is_not_covered()
    {
        Minute[] minutes = Minutes(Monday, Monday.AddDays(2), seed: 5);
        var service = new Service(minutes);

        HistoryRead<HistoryCandle> read = await ShareCandles.Read(new TradingCalendar([Session(Monday)]), Hour, Msk(Monday, 0), Msk(Monday.AddDays(2), 0), service.Read, CancellationToken.None);

        Assert.That(read.Coverage, Is.EqualTo(new[] { new TimeRange(Msk(Monday, 10), Msk(Monday, 19)) }), "what was read, within the known day");
        Assert.That(read.Items.Select(candle => TradingCalendar.DayOf(candle.OpenTime)).Distinct(), Is.EqualTo(new[] { Monday }));
    }

    [TestCase("5m")]
    [TestCase("15m")]
    [TestCase("1h")]
    [TestCase("4h")]
    [TestCase("1d")]
    public async Task On_a_random_year_every_candle_equals_the_candle_of_the_minutes_of_its_window(string name)
    {
        Timeframes.TryParse(name, out TimeSpan timeframe);
        var from = new DateOnly(2025, 12, 1);
        var until = new DateOnly(2026, 12, 1);
        // Before 2026-03-23 the session ended at 18:40 with the auction to 18:50.
        var change = new DateOnly(2026, 3, 23);
        var calendar = new TradingCalendar([.. Weekdays(from, change, "10:00", "18:40", "18:50"), .. Weekdays(change, until)]);
        Minute[] minutes = Minutes(from, until, seed: 42);
        var service = new Service(minutes);

        HistoryRead<HistoryCandle> read = await ShareCandles.Read(calendar, timeframe, Msk(from, 0), Msk(until, 0), service.Read, CancellationToken.None);

        TimeRange[] windows = [.. calendar.Windows(Msk(from, 0), Msk(until, 0), timeframe)];
        HistoryCandle[] expected = [.. windows.Select(window => FromMinutes(minutes, window.From, window.Until)).OfType<HistoryCandle>()];
        Assert.That(read.Items.Select(candle => (candle.OpenTime, candle.CloseTime)), Is.EqualTo(expected.Select(candle => (candle.OpenTime, candle.CloseTime))));
        Assert.That(read.Items.Select(Values), Is.EqualTo(expected.Select(Values)), "prices, volume, buy volume and turnover");
        Assert.That(read.Items.Any(candle => candle.CloseTime == Msk(2026, 3, 20, 18, 50)), Is.True, "a day of the former hours");
    }

    // The values of a candle as numbers: the text of a sum may have other trailing zeros.
    private static (DateTimeOffset, decimal, decimal, decimal, decimal, decimal, decimal?, decimal?) Values(HistoryCandle candle)
    {
        return (candle.OpenTime, D(candle.Open), D(candle.High), D(candle.Low), D(candle.Close), D(candle.Volume), candle.Turnover is null ? null : D(candle.Turnover),
            candle.BuyVolume is null ? null : D(candle.BuyVolume));
    }

    private static decimal D(string text)
    {
        return decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    // The candle of the minutes with trades opened in [from, until), as the service and the live feed build one.
    private static HistoryCandle? FromMinutes(Minute[] minutes, DateTimeOffset from, DateTimeOffset until)
    {
        int first = Start(minutes, from);
        int end = Start(minutes, until);
        Minute[] traded = [.. minutes[first..end].Where(minute => minute.Volume > 0)];
        return traded.Length == 0
            ? null
            : new HistoryCandle(
                from,
                Text(traded[0].OpenPrice),
                Text(traded.Max(minute => minute.High)),
                Text(traded.Min(minute => minute.Low)),
                Text(traded[^1].Close),
                Text(traded.Sum(minute => minute.Volume)),
                Text(traded.Sum(minute => minute.Turnover)),
                Text(traded.Sum(minute => minute.BuyVolume))) { CloseTime = until };
    }

    private static string Text(decimal value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    // The index of the first minute opened at or after the moment; the minutes go in the order of their opens.
    private static int Start(Minute[] minutes, DateTimeOffset moment)
    {
        int low = 0;
        int high = minutes.Length;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (minutes[middle].Open < moment)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    // Minutes of every session of the days, the morning and the evening ones included, 06:50 to 23:50 Moscow: a random walk
    // with every tenth minute without trades; the turnover is the estimate of the service, volume × (high + low + close) / 3,
    // to eight digits.
    private static Minute[] Minutes(DateOnly from, DateOnly until, int seed)
    {
        var random = new Random(seed);
        decimal price = 300m;
        List<Minute> minutes = [];
        for (DateOnly day = from; day < until; day = day.AddDays(1))
        {
            for (DateTimeOffset open = Msk(day, 6, 50); open < Msk(day, 23, 50); open += TimeSpan.FromMinutes(1))
            {
                decimal openPrice = price;
                decimal close = Math.Max(1, price + random.Next(-50, 51) / 100m);
                decimal high = Math.Max(openPrice, close) + random.Next(0, 20) / 100m;
                decimal low = Math.Max(0.01m, Math.Min(openPrice, close) - random.Next(0, 20) / 100m);
                decimal volume = random.Next(10) == 0 ? 0 : random.Next(1, 1000);
                decimal buy = Math.Floor(volume * random.Next(0, 101) / 100m);
                minutes.Add(new Minute(open, openPrice, high, low, close, volume, Math.Round(volume * (high + low + close) / 3, 8), buy));
                price = close;
            }
        }

        return [.. minutes];
    }

    private sealed record Minute(DateTimeOffset Open, decimal OpenPrice, decimal High, decimal Low, decimal Close, decimal Volume, decimal Turnover, decimal BuyVolume);

    // The market-data service: candles of an interval on the grid of UTC from the minutes, covered from a moment on.
    private sealed class Service(Minute[] minutes)
    {
        public DateTimeOffset CoveredFrom { get; init; } = DateTimeOffset.MinValue;

        public List<TimeSpan> Intervals { get; } = [];

        public Task<HistoryRead<HistoryCandle>> Read(TimeSpan interval, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
        {
            Assert.That(from.UtcTicks % interval.Ticks, Is.Zero, "the window of a read is on the grid of its interval");
            Assert.That(to.UtcTicks % interval.Ticks, Is.Zero);
            Intervals.Add(interval);
            List<HistoryCandle> candles = [];
            for (DateTimeOffset open = from; open < to; open += interval)
            {
                if (FromMinutes(minutes, open, open + interval) is { } candle)
                {
                    candles.Add(candle with { CloseTime = null });
                }
            }

            DateTimeOffset start = from > CoveredFrom ? from : CoveredFrom;
            return Task.FromResult(new HistoryRead<HistoryCandle>(start < to ? [new TimeRange(start, to)] : [], candles));
        }
    }
}
