using System.Globalization;

using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Queries.Market;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.Execution;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Tests.Unit.Application.Services.Market;

namespace ProfitFox.Tests.Unit.Application.Queries.Market;

/// <summary>
///     Change redesign-pair-page, task 8.2: «Индикаторы сейчас» of a pair from three reads — the candles of 1h and 1d and the
///     daily open interest —, the candles of <c>BTCUSDT</c> shared by all pairs, the answer kept 5 minutes (design.md,
///     decision 9; spec pair-summary «Обновление и ответ «Индикаторов сейчас»»).
/// </summary>
public sealed class GetPairIndicatorsQueryHandlerTests
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 11, 22, 14, 32, 5, TimeSpan.Zero);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    [Test]
    public async Task A_pair_has_levels_rsi_of_four_timeframes_averages_its_place_against_btc_and_of_its_open_interest()
    {
        var history = new IndicatorHistory();
        GetPairIndicatorsQueryHandler handler = Handler(history, out _);

        PairIndicatorsInternal? indicators = await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(indicators!.Loading, Is.False);
        Assert.That(indicators.Levels, Is.Not.Empty);
        Assert.That(indicators.Levels.Select(level => level.Price), Is.Ordered.Descending);
        Assert.That(indicators.Rsi.Select(rsi => rsi.Timeframe), Is.EqualTo(new[] { "1h", "4h", "1d", "1w" }));
        Assert.That(indicators.Rsi.Select(rsi => rsi.Value), Has.All.Not.Null);
        Assert.That(indicators.Sma50, Is.Not.Null);
        Assert.That(indicators.Sma200, Is.Not.Null);
        Assert.That(indicators.Order, Is.Not.Null);
        Assert.That(indicators.AgainstBtc, Is.Not.Null);
        Assert.That(indicators.AgainstBtc!.Correlation, Is.Not.Null);
        Assert.That(indicators.AgainstBtc.Change7d, Is.Not.Null);
        Assert.That(indicators.AgainstBtc.Change30d, Is.Not.Null, "the close of 30 days before is that of a day: 720 hours end short of it");
        Assert.That(indicators.Volatility, Is.Not.Null);
        Assert.That(indicators.InterestPlace, Is.Not.Null);
        // Change redesign-pair-page, task 11.11: the place of the daily RSI in its year from the same 500 days, and the
        // volatility of BTCUSDT from its candles already read.
        List<decimal> days = [.. history.Closed("SOLUSDT-id", Day, 500, Now).Select(candle => decimal.Parse(candle.Close, CultureInfo.InvariantCulture))];
        Assert.That(indicators.RsiPlace, Is.EqualTo(IndicatorsNow.Place(IndicatorsNow.RsiSeries(days))));
        Assert.That(indicators.RsiPlace!.Days, Is.EqualTo(365));
        Assert.That(indicators.YearDays, Is.EqualTo(365));
        List<ClosedCandle> btcDays = [.. history.Closed("BTCUSDT-id", Day, 500, Now).Select(candle => candle.ToClosedCandle(Day))];
        Assert.That(indicators.BtcVolatility, Is.EqualTo(IndicatorsNow.Volatility(btcDays)));
        Assert.That(history.Asked, Is.EquivalentTo(new[]
        {
            ("SOLUSDT-id", "1h", 721), ("SOLUSDT-id", "1d", 500), ("SOLUSDT-id", "oi", 366),
            ("BTCUSDT-id", "1h", 721), ("BTCUSDT-id", "1d", 500)
        }));
    }

    // Design.md, decision 9: the live candle is not counted — the price and RSI of 1h are those of the closed hours.
    [Test]
    public async Task The_live_candle_is_not_counted()
    {
        var history = new IndicatorHistory { LiveClose = 1000m };
        GetPairIndicatorsQueryHandler handler = Handler(history, out _);

        PairIndicatorsInternal? indicators = await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);

        List<decimal> closes = [.. history.Closed("SOLUSDT-id", Hour, 721, Now).Select(candle => decimal.Parse(candle.Close, CultureInfo.InvariantCulture))];
        Assert.That(indicators!.Price, Is.EqualTo(closes[^1]));
        Assert.That(indicators.Rsi[0].Value, Is.EqualTo(IndicatorsNow.Rsi(closes)));
        Assert.That(indicators.Levels.Select(level => level.Price), Has.None.EqualTo(1000m));
    }

    // Design.md, decision 9: the candles of BTCUSDT are read once for all pairs.
    [Test]
    public async Task The_candles_of_btc_are_read_once_for_two_pairs()
    {
        var history = new IndicatorHistory();
        GetPairIndicatorsQueryHandler handler = Handler(history, out _, "SOLUSDT", "ETHUSDT", "BTCUSDT");

        await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);
        await handler.Handle(new GetPairIndicatorsQuery("ETHUSDT"), CancellationToken.None);

        Assert.That(history.Asked.Count(asked => asked.Id == "BTCUSDT-id"), Is.EqualTo(2), "1h and 1d once");
    }

    // Spec «Пара против BTC»: on the page of BTCUSDT there are no rows against BTC.
    [Test]
    public async Task Btc_has_nothing_against_itself()
    {
        var history = new IndicatorHistory();
        GetPairIndicatorsQueryHandler handler = Handler(history, out _, "BTCUSDT");

        PairIndicatorsInternal? indicators = await handler.Handle(new GetPairIndicatorsQuery("BTCUSDT"), CancellationToken.None);

        Assert.That(indicators!.AgainstBtc, Is.Null);
        Assert.That(indicators.Volatility, Is.Not.Null);
        Assert.That(indicators.BtcVolatility, Is.Null, "no line of BTC under its own");
        Assert.That(indicators.InterestPlace, Is.Not.Null);
    }

    // Closing review of group 11: the calendar of the shares is read under the limit of the page; one that hangs or fails
    // gives an answer that loads, as the other reads of the indicators.
    [TestCase(true)]
    [TestCase(false)]
    public async Task A_calendar_that_hangs_or_fails_gives_an_answer_that_loads(bool hangs)
    {
        var clock = new FakeTimeProvider(Now);
        var catalog = new ChartPairsTests.CountedCatalog("BTCUSDT") { ShareSymbols = ["SBER"] };
        var calendars = new Calendars { Hang = hangs, Failure = hangs ? null : new HistoryUnavailableException("the schedule did not answer") };
        var handler = new GetPairIndicatorsQueryHandler(new ChartPairs(catalog, clock), new IndicatorHistory(), clock, new AnswerMemory(clock), calendars: calendars);

        Task<PairIndicatorsInternal?> answer = handler.Handle(new GetPairIndicatorsQuery("SBER"), CancellationToken.None);
        for (int wait = 0; wait < 500 && calendars.Asked == 0; wait++)
        {
            await Task.Delay(10);
        }

        clock.Advance(PageReads.Limit);
        PairIndicatorsInternal? indicators = await answer.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(indicators!.Loading, Is.True);
    }

    // Scenario «Ответ акции»: a share has no rows against BTC and no place of its open interest; its candles are those of its
    // calendar.
    [Test]
    public async Task A_share_has_nothing_against_btc_and_no_place_of_open_interest()
    {
        var history = new IndicatorHistory();
        var clock = new FakeTimeProvider(Now);
        var catalog = new ChartPairsTests.CountedCatalog("BTCUSDT") { ShareSymbols = ["SBER"] };
        var handler = new GetPairIndicatorsQueryHandler(new ChartPairs(catalog, clock), history, clock, new AnswerMemory(clock), calendars: new Calendars());

        PairIndicatorsInternal? indicators = await handler.Handle(new GetPairIndicatorsQuery("SBER"), CancellationToken.None);

        Assert.That(indicators!.AgainstBtc, Is.Null);
        Assert.That(indicators.InterestPlace, Is.Null);
        Assert.That(indicators.BtcVolatility, Is.Null);
        Assert.That(indicators.RsiPlace!.Year, Is.EqualTo(252), "a year of a share is 252 trading days");
        Assert.That(indicators.YearDays, Is.EqualTo(252), "closing review of group 11: the caption of the volatility comes from the answer");
        Assert.That(indicators.Volatility, Is.Not.Null);
        Assert.That(indicators.Rsi[0].Value, Is.Not.Null);
        Assert.That(history.Asked, Is.EquivalentTo(new[] { ("SBER-id", "share 1h", 721), ("SBER-id", "share 1d", 500) }));
    }

    // Without BTCUSDT in the set the pair has no rows against it, and its answer does not wait for it.
    [Test]
    public async Task Without_btc_in_the_set_a_pair_has_no_rows_against_it()
    {
        GetPairIndicatorsQueryHandler handler = Handler(new IndicatorHistory(), out _, "SOLUSDT");

        PairIndicatorsInternal? indicators = await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(indicators!.Loading, Is.False);
        Assert.That(indicators.AgainstBtc, Is.Null);
    }

    [Test]
    public async Task A_pair_outside_the_set_has_no_answer()
    {
        GetPairIndicatorsQueryHandler handler = Handler(new IndicatorHistory(), out _);

        Assert.That(await handler.Handle(new GetPairIndicatorsQuery("NOPEUSDT"), CancellationToken.None), Is.Null);
    }

    // Spec «Обновление и ответ «Индикаторов сейчас»»: counted again at least every 5 minutes.
    [Test]
    public async Task The_answer_is_kept_5_minutes()
    {
        var history = new IndicatorHistory();
        GetPairIndicatorsQueryHandler handler = Handler(history, out FakeTimeProvider clock, "SOLUSDT");

        await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(4));
        await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);
        int once = history.Asked.Count(asked => asked.Id == "SOLUSDT-id");
        clock.Advance(TimeSpan.FromMinutes(1));
        await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(once, Is.EqualTo(3));
        Assert.That(history.Asked.Count(asked => asked.Id == "SOLUSDT-id"), Is.EqualTo(6));
    }

    [Test]
    public async Task While_the_service_loads_the_candles_the_answer_is_loading_and_asked_again_in_seconds()
    {
        var history = new IndicatorHistory { Loading = true };
        GetPairIndicatorsQueryHandler handler = Handler(history, out FakeTimeProvider clock, "SOLUSDT");

        PairIndicatorsInternal? indicators = await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);
        history.Loading = false;
        clock.Advance(AnswerMemory.BriefKeep);
        PairIndicatorsInternal? later = await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(indicators!.Loading, Is.True);
        Assert.That(later!.Loading, Is.False);
    }

    // Review of group 8: the open interest of a year that still loads takes only its line — the levels and the indicators
    // come with the candles of the pair —, and the answer short of it is kept as briefly as a failure.
    [Test]
    public async Task Without_the_open_interest_of_the_year_the_levels_come_and_the_place_is_asked_again_in_seconds()
    {
        var history = new IndicatorHistory { InterestLoading = true };
        GetPairIndicatorsQueryHandler handler = Handler(history, out FakeTimeProvider clock);

        PairIndicatorsInternal? first = await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);
        history.InterestLoading = false;
        clock.Advance(AnswerMemory.BriefKeep);
        PairIndicatorsInternal? later = await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(first!.Loading, Is.False);
        Assert.That(first.Levels, Is.Not.Empty);
        Assert.That(first.Rsi.Select(rsi => rsi.Value), Has.All.Not.Null);
        Assert.That(first.AgainstBtc, Is.Not.Null);
        Assert.That(first.InterestPlace, Is.Null);
        Assert.That(later!.InterestPlace, Is.Not.Null);
        Assert.That(history.Asked.Count(asked => asked.What == "oi"), Is.EqualTo(2));
    }

    [Test]
    public async Task A_failure_of_the_open_interest_of_the_year_takes_only_its_place()
    {
        var history = new IndicatorHistory { InterestFailure = new HistoryUnavailableException("the service did not answer") };
        GetPairIndicatorsQueryHandler handler = Handler(history, out _);

        PairIndicatorsInternal? indicators = await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(indicators!.Levels, Is.Not.Empty);
        Assert.That(indicators.InterestPlace, Is.Null);
    }

    // Review of group 8: the limit of the page counts each attempt of the read of the open interest of a year.
    [Test]
    public async Task The_open_interest_of_the_year_is_read_under_the_limit_of_each_attempt()
    {
        var history = new IndicatorHistory();
        GetPairIndicatorsQueryHandler handler = Handler(history, out _);

        await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(history.InterestSteps, Has.All.Not.Null);
    }

    [Test]
    public async Task Without_the_candles_of_btc_the_levels_and_rsi_come_and_btc_is_asked_again_in_seconds()
    {
        var history = new IndicatorHistory { BtcLoading = true };
        GetPairIndicatorsQueryHandler handler = Handler(history, out FakeTimeProvider clock);

        PairIndicatorsInternal? first = await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);
        history.BtcLoading = false;
        clock.Advance(AnswerMemory.BriefKeep);
        PairIndicatorsInternal? later = await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(first!.Loading, Is.False);
        Assert.That(first.Levels, Is.Not.Empty);
        Assert.That(first.Rsi.Select(rsi => rsi.Value), Has.All.Not.Null);
        Assert.That(first.AgainstBtc, Is.Null);
        Assert.That(first.InterestPlace, Is.Not.Null);
        Assert.That(later!.AgainstBtc, Is.Not.Null);
    }

    // Review of group 8: at 23:20 UTC the change of 30 days is from the close of the hour of 23:00 thirty days before, not
    // from that of a day 23 hours earlier; the same for 7 days.
    [Test]
    public async Task At_23_20_the_change_of_30_days_is_from_the_close_of_the_hour_30_days_before()
    {
        var now = new DateTimeOffset(2026, 11, 22, 23, 20, 0, TimeSpan.Zero);
        DateTimeOffset end = now.AddMinutes(-20);
        var history = new IndicatorHistory();
        GetPairIndicatorsQueryHandler handler = Handler(history, out _, now, "SOLUSDT", "BTCUSDT");

        PairIndicatorsInternal? indicators = await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(indicators!.AgainstBtc!.Change30d, Is.EqualTo(Change("SOLUSDT-id", end, 30) - Change("BTCUSDT-id", end, 30)));
        Assert.That(indicators.AgainstBtc.Change7d, Is.EqualTo(Change("SOLUSDT-id", end, 7) - Change("BTCUSDT-id", end, 7)));
    }

    // Review of group 8: a first hour without a candle does not take the levels of 30 days away.
    [Test]
    public async Task A_first_hour_without_a_candle_keeps_the_levels_of_30_days()
    {
        DateTimeOffset first = Floor(Now, Hour) - (721 * Hour);
        // The first two hours of the read had no trades: the term of 30 days is told by the days of the pair.
        var history = new IndicatorHistory { Quiet = (_, open, interval) => interval == Hour && (open == first || open == first + Hour) };
        GetPairIndicatorsQueryHandler handler = Handler(history, out _);

        PairIndicatorsInternal? indicators = await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(indicators!.Levels.SelectMany(level => level.Marks).Select(mark => mark.Days).Distinct(), Is.EquivalentTo(new[] { 1, 7, 30 }));
    }

    // Review of group 8: after the hour turns, the pair and BTCUSDT are compared over the same span.
    [Test]
    public async Task After_the_hour_turns_the_pair_and_btc_end_at_the_same_hour()
    {
        var history = new IndicatorHistory();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 22, 13, 59, 30, TimeSpan.Zero));
        var handler = new GetPairIndicatorsQueryHandler(new ChartPairs(new ChartPairsTests.CountedCatalog("SOLUSDT", "ETHUSDT", "BTCUSDT"), clock), history, clock, new AnswerMemory(clock));

        await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(1));
        PairIndicatorsInternal? indicators = await handler.Handle(new GetPairIndicatorsQuery("ETHUSDT"), CancellationToken.None);

        var end = new DateTimeOffset(2026, 11, 22, 14, 0, 0, TimeSpan.Zero);
        Assert.That(indicators!.AgainstBtc!.Change7d, Is.EqualTo(Change("ETHUSDT-id", end, 7) - Change("BTCUSDT-id", end, 7)));
    }

    // The change of the price of the fake from the close `days` before `end` to the close at `end`.
    private static decimal Change(string instrumentId, DateTimeOffset end, int days)
    {
        return (IndicatorHistory.Price(instrumentId, end) / IndicatorHistory.Price(instrumentId, end - (days * Day))) - 1;
    }

    private static DateTimeOffset Floor(DateTimeOffset time, TimeSpan interval)
    {
        return new DateTimeOffset(time.UtcTicks - (time.UtcTicks % interval.Ticks), TimeSpan.Zero);
    }

    private static GetPairIndicatorsQueryHandler Handler(IRecentHistory history, out FakeTimeProvider clock, params string[] symbols)
    {
        return Handler(history, out clock, Now, symbols);
    }

    private static GetPairIndicatorsQueryHandler Handler(IRecentHistory history, out FakeTimeProvider clock, DateTimeOffset now, params string[] symbols)
    {
        clock = new FakeTimeProvider(now);
        string[] set = symbols.Length == 0 ? ["SOLUSDT", "BTCUSDT"] : symbols;
        return new GetPairIndicatorsQueryHandler(new ChartPairs(new ChartPairsTests.CountedCatalog(set), clock), history, clock, new AnswerMemory(clock));
    }

    private sealed class Calendars : ITradingCalendarProvider
    {
        public bool Hang { get; init; }

        public Exception? Failure { get; init; }

        public int Asked { get; private set; }

        public async ValueTask<TradingCalendar> Get(Exchange exchange, CancellationToken cancellation)
        {
            Asked++;
            if (Hang)
            {
                await Task.Delay(Timeout.Infinite, CancellationToken.None);
            }

            return Failure is not null ? throw Failure : new TradingCalendar([]);
        }
    }

    // Prices that are a function of the time, the same in the candles of an hour and of a day, for every pair its own: the
    // service gives the `limit` candles closed before the hour or the day of `before`, and the fake one live candle more,
    // which the handler must not count. It records what is asked.
    private sealed class IndicatorHistory : IRecentHistory
    {
        public List<(string Id, string What, int Count)> Asked { get; } = [];

        public bool Loading { get; set; }

        public decimal? LiveClose { get; init; }

        public bool InterestLoading { get; set; }

        public Exception? InterestFailure { get; set; }

        public bool BtcLoading { get; set; }

        public List<IReadSteps?> InterestSteps { get; } = [];

        // Candles the service has none of: a window without trades.
        public Func<string, DateTimeOffset, TimeSpan, bool>? Quiet { get; init; }

        // The price of a pair at a moment.
        public static decimal Price(string instrumentId, DateTimeOffset time)
        {
            double hours = (time - DateTimeOffset.UnixEpoch).TotalHours;
            double period = instrumentId.StartsWith("BTC", StringComparison.Ordinal) ? 37 : instrumentId.StartsWith("ETH", StringComparison.Ordinal) ? 23 : 11;
            return Math.Round((decimal)(100 * (1 + (0.05 * Math.Sin(hours / period)) + (0.0001 * (hours % 997)))), 4);
        }

        public List<HistoryCandle> Closed(string instrumentId, TimeSpan interval, int limit, DateTimeOffset before)
        {
            return [.. Window(instrumentId, interval, limit, before).Where(candle => candle.OpenTime + interval <= before)];
        }

        public Task<RecentRead<HistoryCandle>> Candles(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation)
        {
            bool loading = Loading || (BtcLoading && instrumentId == "BTCUSDT-id");
            return Read(instrumentId, interval == Hour ? "1h" : "1d", limit, loading, () => Window(instrumentId, interval, limit, before));
        }

        public Task<RecentRead<HistoryCandle>> ShareCandles(string instrumentId, TradingCalendar calendar, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation)
        {
            return Read(instrumentId, interval == Hour ? "share 1h" : "share 1d", limit, Loading, () => Window(instrumentId, interval, limit, before));
        }

        public Task<RecentRead<OpenInterestPoint>> OpenInterestPoints(string instrumentId, TimeSpan interval, DateTimeOffset before, int count, CancellationToken cancellation, IReadSteps? steps = null)
        {
            lock (Asked)
            {
                Asked.Add((instrumentId, "oi", count));
                InterestSteps.Add(steps);
            }

            if (InterestFailure is not null)
            {
                throw InterestFailure;
            }

            return Task.FromResult(InterestLoading ? RecentRead<OpenInterestPoint>.StillLoading : new RecentRead<OpenInterestPoint>(false, [.. Enumerable.Range(0, count).Select(index => new OpenInterestPoint(Now - ((count - 1 - index) * Day), 1000m + (index % 37)))]));
        }

        public Task<RecentRead<HistoryPayment>> Funding(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
        {
            throw new NotSupportedException();
        }

        public Task<RecentRead<OpenInterestPoint>> OpenInterest(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation, IReadSteps? steps = null)
        {
            throw new NotSupportedException();
        }

        public Task<RecentRead<LongShortPoint>> LongShortPoints(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
        {
            throw new NotSupportedException();
        }

        private Task<RecentRead<HistoryCandle>> Read(string instrumentId, string what, int limit, bool loading, Func<List<HistoryCandle>> candles)
        {
            lock (Asked)
            {
                Asked.Add((instrumentId, what, limit));
            }

            return Task.FromResult(loading ? RecentRead<HistoryCandle>.StillLoading : new RecentRead<HistoryCandle>(false, candles()));
        }

        // The `limit` candles closed before the interval of `before`, and the live one.
        private List<HistoryCandle> Window(string instrumentId, TimeSpan interval, int limit, DateTimeOffset before)
        {
            var live = new DateTimeOffset(before.UtcTicks - (before.UtcTicks % interval.Ticks), TimeSpan.Zero);
            List<HistoryCandle> candles = [];
            for (int back = limit; back >= 0; back--)
            {
                DateTimeOffset open = live - (back * interval);
                if (Quiet?.Invoke(instrumentId, open, interval) == true)
                {
                    continue;
                }

                decimal start = Price(instrumentId, open);
                decimal close = back == 0 ? LiveClose ?? Price(instrumentId, before) : Price(instrumentId, open + interval);
                candles.Add(new HistoryCandle(open, Text(start), Text(Math.Max(start, close) * 1.002m), Text(Math.Min(start, close) * 0.998m), Text(close), "10", null, null));
            }

            return candles;
        }

        private static string Text(decimal value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
