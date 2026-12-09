using System.Globalization;

using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Queries.Market;
using ProfitFox.Application.Services.Market;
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
        Assert.That(history.Asked, Is.EquivalentTo(new[]
        {
            ("SOLUSDT-id", "1h", 720), ("SOLUSDT-id", "1d", 500), ("SOLUSDT-id", "oi", 366),
            ("BTCUSDT-id", "1h", 720), ("BTCUSDT-id", "1d", 500)
        }));
    }

    // Design.md, decision 9: the live candle is not counted — the price and RSI of 1h are those of the closed hours.
    [Test]
    public async Task The_live_candle_is_not_counted()
    {
        var history = new IndicatorHistory { LiveClose = 1000m };
        GetPairIndicatorsQueryHandler handler = Handler(history, out _);

        PairIndicatorsInternal? indicators = await handler.Handle(new GetPairIndicatorsQuery("SOLUSDT"), CancellationToken.None);

        List<decimal> closes = [.. history.Closed("SOLUSDT-id", Hour, 720).Select(candle => decimal.Parse(candle.Close, CultureInfo.InvariantCulture))];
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
        Assert.That(indicators.InterestPlace, Is.Not.Null);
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
        Assert.That(indicators.Rsi[0].Value, Is.Not.Null);
        Assert.That(history.Asked, Is.EquivalentTo(new[] { ("SBER-id", "share 1h", 720), ("SBER-id", "share 1d", 500) }));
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

    private static GetPairIndicatorsQueryHandler Handler(IRecentHistory history, out FakeTimeProvider clock, params string[] symbols)
    {
        clock = new FakeTimeProvider(Now);
        string[] set = symbols.Length == 0 ? ["SOLUSDT", "BTCUSDT"] : symbols;
        return new GetPairIndicatorsQueryHandler(new ChartPairs(new ChartPairsTests.CountedCatalog(set), clock), history, clock, new AnswerMemory(clock));
    }

    private sealed class Calendars : ITradingCalendarProvider
    {
        public ValueTask<TradingCalendar> Get(Exchange exchange, CancellationToken cancellation)
        {
            return ValueTask.FromResult(new TradingCalendar([]));
        }
    }

    // A walk of prices for every pair, a candle of each hour and day up to now — the last one of each live —, a point of
    // open interest a day; it records what is asked.
    private sealed class IndicatorHistory : IRecentHistory
    {
        public List<(string Id, string What, int Count)> Asked { get; } = [];

        public bool Loading { get; set; }

        public decimal? LiveClose { get; init; }

        public List<HistoryCandle> Closed(string instrumentId, TimeSpan interval, int limit)
        {
            return [.. Walk(instrumentId, interval, limit).Where(candle => candle.OpenTime + interval <= Now)];
        }

        public Task<RecentRead<HistoryCandle>> Candles(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation)
        {
            return Read(instrumentId, interval == Hour ? "1h" : "1d", limit, () => Walk(instrumentId, interval, limit));
        }

        public Task<RecentRead<HistoryCandle>> ShareCandles(string instrumentId, TradingCalendar calendar, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation)
        {
            return Read(instrumentId, interval == Hour ? "share 1h" : "share 1d", limit, () => Walk(instrumentId, interval, limit));
        }

        public Task<RecentRead<OpenInterestPoint>> OpenInterestPoints(string instrumentId, TimeSpan interval, DateTimeOffset before, int count, CancellationToken cancellation)
        {
            lock (Asked)
            {
                Asked.Add((instrumentId, "oi", count));
            }

            return Task.FromResult(new RecentRead<OpenInterestPoint>(Loading, [.. Enumerable.Range(0, count).Select(index => new OpenInterestPoint(Now - ((count - 1 - index) * Day), 1000m + (index % 37)))]));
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

        private Task<RecentRead<HistoryCandle>> Read(string instrumentId, string what, int limit, Func<List<HistoryCandle>> candles)
        {
            lock (Asked)
            {
                Asked.Add((instrumentId, what, limit));
            }

            return Task.FromResult(Loading ? RecentRead<HistoryCandle>.StillLoading : new RecentRead<HistoryCandle>(false, candles()));
        }

        // The last `limit` candles up to the live one, a random walk of its own for every pair.
        private List<HistoryCandle> Walk(string instrumentId, TimeSpan interval, int limit)
        {
            var random = new Random(instrumentId.GetHashCode(StringComparison.Ordinal) ^ (int)interval.TotalMinutes);
            var live = new DateTimeOffset(Now.UtcTicks - (Now.UtcTicks % interval.Ticks), TimeSpan.Zero);
            decimal price = 100;
            List<HistoryCandle> candles = [];
            for (int back = limit - 1; back >= 0; back--)
            {
                decimal open = price;
                price = Math.Round(price * (1 + ((decimal)random.NextDouble() - 0.5m) / 50), 4);
                decimal close = back == 0 && LiveClose is { } live2 ? live2 : price;
                candles.Add(new HistoryCandle(live - (back * interval), Text(open), Text(Math.Max(open, close) * 1.002m), Text(Math.Min(open, close) * 0.998m), Text(close), "10", null, null));
            }

            return candles;
        }

        private static string Text(decimal value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
