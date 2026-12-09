using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Queries.Market;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Tests.Unit.Application.Services.Market;

namespace ProfitFox.Tests.Unit.Application.Queries.Market;

/// <summary>
///     Change redesign-pair-page, task 5.4: the liquidations of a pair — the ten windows that end now (spec pair-liquidations
///     «Ликвидации в окне», «Неполные минуты»), the twenty largest minutes of the day («Вкладка «Ликвидации»»), the sums of
///     every candle of a page of the chart («Ликвидации по свечам») — for a share nothing, for a pair outside the set no
///     answer, and the answer kept 10 seconds (design.md, decision 6).
/// </summary>
public sealed class GetPairLiquidationsQueryHandlerTests
{
    private static readonly DateTimeOffset Today = new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);
    private static readonly int[] PairWindowLengths = [5, 15, 30, 60, 240, 480, 720, 960, 1200, 1440];

    private static DateTimeOffset At(int hour, int minute, int second = 0)
    {
        return Today.AddHours(hour).AddMinutes(minute).AddSeconds(second);
    }

    // Scenario «Окно 15 минут»: at 14:37:20 the window of 15 minutes holds the minutes opened after 14:22:20.
    [Test]
    public async Task A_window_holds_the_minutes_opened_after_its_start_and_the_current_one()
    {
        var history = new LiquidationHistory([Longs(At(14, 20), 50_000m), Longs(At(14, 30), 70_000m), Longs(At(14, 37), 1_000m)]);
        (GetPairLiquidationsQueryHandler handler, _) = Handler(history, At(14, 37, 20));

        PairLiquidationsInternal? answer = await handler.Handle(new GetPairLiquidationsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(answer!.Loading, Is.False);
        Assert.That(answer.Windows.Select(window => window.Minutes), Is.EqualTo(PairWindowLengths));
        Assert.That(Window(answer, 5).Longs, Is.EqualTo(1_000m), "the current minute is in");
        Assert.That(Window(answer, 15).Longs, Is.EqualTo(71_000m), "14:20 opened before 14:22:20");
        Assert.That(Window(answer, 30).Longs, Is.EqualTo(121_000m));
        Assert.That(Window(answer, 15).Shorts, Is.Zero);
        Assert.That(history.Reads.Single(), Is.EqualTo(("minutes", TimeSpan.FromMinutes(1), At(14, 37) - TimeSpan.FromDays(1), At(14, 38))));
    }

    // Scenario «Тихий час»: a window without liquidations gives 0.
    [Test]
    public async Task A_window_without_liquidations_gives_zero()
    {
        var history = new LiquidationHistory([Longs(At(10, 0), 3_000m)]);
        (GetPairLiquidationsQueryHandler handler, _) = Handler(history, At(14, 37, 20));

        PairLiquidationsInternal? answer = await handler.Handle(new GetPairLiquidationsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That((Window(answer!, 60).Longs, Window(answer!, 60).Shorts), Is.EqualTo((0m, 0m)));
        Assert.That(Window(answer!, 480).Longs, Is.EqualTo(3_000m));
    }

    // Scenarios «Простой сервиса данных» and «Все минуты целые».
    [Test]
    public async Task A_window_with_a_minute_heard_not_wholly_is_incomplete()
    {
        var history = new LiquidationHistory(
        [
            Longs(At(14, 0), 500m) with { Valid = false },
            Longs(At(14, 1), 0m) with { Valid = false },
            Longs(At(14, 2), 0m) with { Valid = false },
            Longs(At(14, 30), 700m)
        ]);
        (GetPairLiquidationsQueryHandler handler, _) = Handler(history, At(14, 37, 20));

        PairLiquidationsInternal? answer = await handler.Handle(new GetPairLiquidationsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(Window(answer!, 60).Incomplete, Is.True);
        Assert.That(Window(answer!, 60).Longs, Is.EqualTo(1_200m), "what was heard");
        Assert.That(Window(answer!, 15).Incomplete, Is.False);
    }

    // Scenario «Крупнейшая минута» of «Вкладка «Ликвидации»»: the twenty largest minutes of the day by their sum.
    [Test]
    public async Task The_largest_minutes_of_the_day_are_twenty_by_their_sum_largest_first()
    {
        List<LiquidationSum> minutes = [.. Enumerable.Range(0, 25).Select(index => Sum(At(10, index), 1_000m * (index + 1), 100m, count: 2))];
        minutes.Add(Sum(At(9, 14), 2_400_000m, 0m, count: 37));
        minutes.Add(Sum(At(14, 37).AddDays(-1), 9_000_000m, 0m, count: 50));
        var history = new LiquidationHistory(minutes);
        (GetPairLiquidationsQueryHandler handler, _) = Handler(history, At(14, 37, 20));

        PairLiquidationsInternal? answer = await handler.Handle(new GetPairLiquidationsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(answer!.Largest, Has.Count.EqualTo(20));
        Assert.That(answer.Largest[0], Is.EqualTo(new LiquidationMinuteInternal(At(9, 14), 2_400_000m, 0m, 37, Incomplete: false)), "the minute of yesterday 14:37 is out of the day");
        Assert.That(answer.Largest.Skip(1).Select(minute => minute.Time), Is.EqualTo(Enumerable.Range(6, 19).Reverse().Select(index => At(10, index))));
        Assert.That(answer.Largest[1].Count, Is.EqualTo(4), "longs and shorts together");
    }

    // Scenarios «Меньше двадцати минут» and «Ликвидаций не было»: a minute heard not wholly without liquidations is no row.
    [TestCase(6, 6)]
    [TestCase(0, 0)]
    public async Task A_day_with_fewer_minutes_gives_fewer_rows(int minutes, int rows)
    {
        List<LiquidationSum> stored = [.. Enumerable.Range(0, minutes).Select(index => Longs(At(11, index), 10m + index))];
        stored.Add(Longs(At(12, 0), 0m) with { Valid = false });
        (GetPairLiquidationsQueryHandler handler, _) = Handler(new LiquidationHistory(stored), At(14, 37, 20));

        PairLiquidationsInternal? answer = await handler.Handle(new GetPairLiquidationsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(answer!.Largest, Has.Count.EqualTo(rows));
    }

    // Scenario «Акция» of «Ликвидации в ответе API»: an empty answer, and the service is not asked.
    [Test]
    public async Task A_share_has_an_empty_answer()
    {
        var history = new LiquidationHistory([Longs(At(14, 0), 10m)]);
        var clock = new FakeTimeProvider(At(14, 37));
        var catalog = new ChartPairsTests.CountedCatalog("SOLUSDT") { ShareSymbols = ["SBER"] };
        var handler = new GetPairLiquidationsQueryHandler(new ChartPairs(catalog, clock), history, clock, new AnswerMemory(clock));
        var chart = new GetPairChartLiquidationsQueryHandler(new ChartPairs(catalog, clock), history, clock, new AnswerMemory(clock));

        PairLiquidationsInternal? answer = await handler.Handle(new GetPairLiquidationsQuery("SBER"), CancellationToken.None);
        PairChartLiquidationsInternal? candles = await chart.Handle(new GetPairChartLiquidationsQuery("SBER", "1h", null), CancellationToken.None);

        Assert.That((answer!.Loading, answer.Windows.Count, answer.Largest.Count), Is.EqualTo((false, 0, 0)));
        Assert.That(candles!.Candles, Is.Empty);
        Assert.That(history.Reads, Is.Empty);
    }

    // Scenario «Пары нет».
    [Test]
    public async Task A_pair_outside_the_set_has_no_answer()
    {
        (GetPairLiquidationsQueryHandler handler, FakeTimeProvider clock) = Handler(new LiquidationHistory([]), At(14, 37));
        var chart = new GetPairChartLiquidationsQueryHandler(new ChartPairs(new ChartPairsTests.CountedCatalog("SOLUSDT"), clock), new LiquidationHistory([]), clock, new AnswerMemory(clock));

        Assert.That(await handler.Handle(new GetPairLiquidationsQuery("NOSUCHUSDT"), CancellationToken.None), Is.Null);
        Assert.That(await chart.Handle(new GetPairChartLiquidationsQuery("NOSUCHUSDT", "1h", null), CancellationToken.None), Is.Null);
    }

    // Design.md, decision 6: the answer of a pair is kept 10 seconds; one read serves the requests that come while it goes.
    [Test]
    public async Task The_answer_of_a_pair_is_kept_10_seconds_and_one_read_serves_those_who_wait()
    {
        var history = new LiquidationHistory([Longs(At(14, 30), 10m)]) { Gate = new TaskCompletionSource() };
        (GetPairLiquidationsQueryHandler handler, FakeTimeProvider clock) = Handler(history, At(14, 37));

        Task<PairLiquidationsInternal?> first = handler.Handle(new GetPairLiquidationsQuery("SOLUSDT"), CancellationToken.None);
        Task<PairLiquidationsInternal?> second = handler.Handle(new GetPairLiquidationsQuery("SOLUSDT"), CancellationToken.None);
        await history.Asked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        history.Gate.SetResult();
        await Task.WhenAll(first, second);
        clock.Advance(TimeSpan.FromSeconds(9));
        await handler.Handle(new GetPairLiquidationsQuery("SOLUSDT"), CancellationToken.None);
        Assert.That(history.Reads, Has.Count.EqualTo(1));

        clock.Advance(TimeSpan.FromSeconds(2));
        await handler.Handle(new GetPairLiquidationsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(history.Reads, Has.Count.EqualTo(2));
    }

    // Design.md, decision 6: a failure is kept no longer than 5 seconds; it goes up as a failure of the service (502).
    [Test]
    public async Task A_failure_is_kept_5_seconds()
    {
        var history = new LiquidationHistory([]) { Failure = new HistoryUnavailableException("the service did not answer") };
        (GetPairLiquidationsQueryHandler handler, FakeTimeProvider clock) = Handler(history, At(14, 37));

        Assert.That(async () => await handler.Handle(new GetPairLiquidationsQuery("SOLUSDT"), CancellationToken.None), Throws.InstanceOf<HistoryUnavailableException>());
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.That(async () => await handler.Handle(new GetPairLiquidationsQuery("SOLUSDT"), CancellationToken.None), Throws.InstanceOf<HistoryUnavailableException>());
        Assert.That(history.Reads, Has.Count.EqualTo(1));

        history.Failure = null;
        clock.Advance(TimeSpan.FromSeconds(2));

        Assert.That(await handler.Handle(new GetPairLiquidationsQuery("SOLUSDT"), CancellationToken.None), Is.Not.Null);
        Assert.That(history.Reads, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task Liquidations_the_service_still_loads_are_told_so_and_kept_5_seconds()
    {
        var history = new LiquidationHistory([]) { Loading = true };
        (GetPairLiquidationsQueryHandler handler, FakeTimeProvider clock) = Handler(history, At(14, 37));

        PairLiquidationsInternal? answer = await handler.Handle(new GetPairLiquidationsQuery("SOLUSDT"), CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(6));
        await handler.Handle(new GetPairLiquidationsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That((answer!.Loading, answer.Windows.Count), Is.EqualTo((true, 0)));
        Assert.That(history.Reads, Has.Count.EqualTo(2));
    }

    // A read out of the time of the page (task 23.2 of add-ideas-and-market) answers that the liquidations load.
    [Test]
    public async Task A_read_out_of_time_answers_that_the_liquidations_load()
    {
        var history = new LiquidationHistory([]) { Failure = new ReadTimedOutException("liquidations", TimeSpan.FromSeconds(10)) };
        (GetPairLiquidationsQueryHandler handler, _) = Handler(history, At(14, 37));

        PairLiquidationsInternal? answer = await handler.Handle(new GetPairLiquidationsQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(answer!.Loading, Is.True);
    }

    // Scenario «Час с ликвидациями» of «Ликвидации по свечам», and the current candle of the first page.
    [Test]
    public async Task The_candles_of_the_first_page_have_the_sums_of_their_minutes_the_current_one_included()
    {
        var history = new LiquidationHistory(
        [
            Sum(At(14, 0), 700_000m, 10_000m),
            Sum(At(14, 59), 500_000m, 300_000m),
            Sum(At(15, 3), 4_000m, 0m),
            Sum(At(12, 30), 0m, 0m) with { Valid = false }
        ]);
        GetPairChartLiquidationsQueryHandler handler = ChartHandler(history, At(15, 12), out _);

        PairChartLiquidationsInternal? chart = await handler.Handle(new GetPairChartLiquidationsQuery("SOLUSDT", "1h", null), CancellationToken.None);

        Assert.That(chart!.Loading, Is.False);
        Assert.That(chart.Timeframe, Is.EqualTo(TimeSpan.FromHours(1)));
        Assert.That(chart.Candles, Is.EqualTo(new[]
        {
            new LiquidationCandleInternal(At(14, 0), 1_200_000m, 310_000m, Incomplete: false),
            new LiquidationCandleInternal(At(15, 0), 4_000m, 0m, Incomplete: false)
        }), "a candle with nothing liquidated has no value");
        Assert.That(history.Reads.Single(), Is.EqualTo(("sums", TimeSpan.FromHours(1), At(15, 0) - (TimeSpan.FromHours(1) * GetPairChartQueryHandler.Page), At(16, 0))));
    }

    // Spec «Панель «Ликвидации»»: the candle of a minute heard not wholly is told so.
    [Test]
    public async Task A_candle_with_a_minute_heard_not_wholly_is_incomplete()
    {
        var history = new LiquidationHistory([Sum(At(14, 10), 100m, 0m), Sum(At(14, 11), 0m, 0m) with { Valid = false }]);
        GetPairChartLiquidationsQueryHandler handler = ChartHandler(history, At(15, 12), out _);

        PairChartLiquidationsInternal? chart = await handler.Handle(new GetPairChartLiquidationsQuery("SOLUSDT", "1h", null), CancellationToken.None);

        Assert.That(chart!.Candles, Is.EqualTo(new[] { new LiquidationCandleInternal(At(14, 0), 100m, 0m, Incomplete: true) }));
    }

    // A page that ends earlier reads the window of its candles, without the current one.
    [Test]
    public async Task A_page_before_reads_the_window_of_its_candles()
    {
        var history = new LiquidationHistory([Sum(At(10, 5).AddDays(-1), 60m, 0m), Sum(At(10, 5), 70m, 0m)]);
        GetPairChartLiquidationsQueryHandler handler = ChartHandler(history, At(15, 12), out _);

        PairChartLiquidationsInternal? chart = await handler.Handle(new GetPairChartLiquidationsQuery("SOLUSDT", "1d", At(0, 0)), CancellationToken.None);

        Assert.That(chart!.Candles, Is.EqualTo(new[] { new LiquidationCandleInternal(Today.AddDays(-1), 60m, 0m, Incomplete: false) }));
        Assert.That(history.Reads.Single(), Is.EqualTo(("sums", TimeSpan.FromDays(1), At(0, 0) - (TimeSpan.FromDays(1) * GetPairChartQueryHandler.Page), At(0, 0))));
    }

    [Test]
    public async Task A_timeframe_outside_the_five_is_refused()
    {
        GetPairChartLiquidationsQueryHandler handler = ChartHandler(new LiquidationHistory([]), At(15, 12), out _);

        Assert.That(async () => await handler.Handle(new GetPairChartLiquidationsQuery("SOLUSDT", "1m", null), CancellationToken.None), Throws.InstanceOf<IdeasRequestException>());
    }

    // Design.md, decision 6: a page of the chart is kept 10 seconds too, one that loads 5.
    [Test]
    public async Task A_page_is_kept_10_seconds_and_one_that_loads_5()
    {
        var history = new LiquidationHistory([Sum(At(15, 3), 4_000m, 0m)]);
        GetPairChartLiquidationsQueryHandler handler = ChartHandler(history, At(15, 12), out FakeTimeProvider clock);

        await handler.Handle(new GetPairChartLiquidationsQuery("SOLUSDT", "1h", null), CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(9));
        await handler.Handle(new GetPairChartLiquidationsQuery("SOLUSDT", "1h", null), CancellationToken.None);
        Assert.That(history.Reads, Has.Count.EqualTo(1));
        clock.Advance(TimeSpan.FromSeconds(2));
        history.Loading = true;
        PairChartLiquidationsInternal? loading = await handler.Handle(new GetPairChartLiquidationsQuery("SOLUSDT", "1h", null), CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(6));
        await handler.Handle(new GetPairChartLiquidationsQuery("SOLUSDT", "1h", null), CancellationToken.None);

        Assert.That(loading!.Loading, Is.True);
        Assert.That(history.Reads, Has.Count.EqualTo(3));
    }

    private static LiquidationWindowInternal Window(PairLiquidationsInternal answer, int minutes)
    {
        return answer.Windows.Single(window => window.Minutes == minutes);
    }

    private static (GetPairLiquidationsQueryHandler Handler, FakeTimeProvider Clock) Handler(IRecentHistory history, DateTimeOffset now)
    {
        var clock = new FakeTimeProvider(now);
        return (new GetPairLiquidationsQueryHandler(new ChartPairs(new ChartPairsTests.CountedCatalog("SOLUSDT"), clock), history, clock, new AnswerMemory(clock)), clock);
    }

    private static GetPairChartLiquidationsQueryHandler ChartHandler(IRecentHistory history, DateTimeOffset now, out FakeTimeProvider clock)
    {
        clock = new FakeTimeProvider(now);
        return new GetPairChartLiquidationsQueryHandler(new ChartPairs(new ChartPairsTests.CountedCatalog("SOLUSDT"), clock), history, clock, new AnswerMemory(clock));
    }

    private static LiquidationSum Longs(DateTimeOffset minute, decimal turnover)
    {
        return new LiquidationSum(minute, turnover > 0 ? new LiquidationSide(turnover / 100m, turnover, 1) : LiquidationSide.None, LiquidationSide.None, Valid: true);
    }

    private static LiquidationSum Sum(DateTimeOffset minute, decimal longs, decimal shorts, int count = 1)
    {
        return new LiquidationSum(minute, new LiquidationSide(longs / 100m, longs, longs > 0 ? count : 0), new LiquidationSide(shorts / 100m, shorts, shorts > 0 ? count : 0), Valid: true);
    }

    // The minutes of liquidations as the service keeps them; it records the reads, by minute or by interval.
    private sealed class LiquidationHistory(IReadOnlyList<LiquidationSum> minutes) : IRecentHistory
    {
        public List<(string Kind, TimeSpan Interval, DateTimeOffset From, DateTimeOffset To)> Reads { get; } = [];

        public TaskCompletionSource? Gate { get; init; }

        public TaskCompletionSource Asked { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public Exception? Failure { get; set; }

        public bool Loading { get; set; }

        public Task<RecentRead<LiquidationSum>> LiquidationMinutes(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
        {
            return Read("minutes", TimeSpan.FromMinutes(1), from, to, cancellation);
        }

        public Task<RecentRead<LiquidationSum>> LiquidationSums(string instrumentId, TimeSpan interval, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
        {
            return Read("sums", interval, from, to, cancellation);
        }

        private async Task<RecentRead<LiquidationSum>> Read(string kind, TimeSpan interval, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
        {
            lock (Reads)
            {
                Reads.Add((kind, interval, from, to));
            }

            Asked.TrySetResult();
            if (Gate is not null)
            {
                await Gate.Task.WaitAsync(cancellation);
            }

            if (Failure is not null)
            {
                throw Failure;
            }

            if (Loading)
            {
                return RecentRead<LiquidationSum>.StillLoading;
            }

            return new RecentRead<LiquidationSum>(
                Loading: false,
                [
                    .. minutes
                        .Where(minute => minute.Time >= from && minute.Time < to)
                        .GroupBy(minute => new DateTimeOffset(minute.Time.UtcTicks - (minute.Time.UtcTicks % interval.Ticks), TimeSpan.Zero))
                        .OrderBy(row => row.Key)
                        .Select(row => new LiquidationSum(row.Key, Side(row.Select(minute => minute.Longs)), Side(row.Select(minute => minute.Shorts)), row.All(minute => minute.Valid)))
                ]);
        }

        private static LiquidationSide Side(IEnumerable<LiquidationSide> sides)
        {
            List<LiquidationSide> all = [.. sides];
            return new LiquidationSide(all.Sum(side => side.Volume), all.Sum(side => side.Turnover), all.Sum(side => side.Count));
        }

        public Task<RecentRead<LongShortPoint>> LongShortPoints(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
        {
            throw new NotSupportedException();
        }

        public Task<RecentRead<HistoryCandle>> Candles(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation)
        {
            throw new NotSupportedException();
        }

        public Task<RecentRead<HistoryCandle>> ShareCandles(string instrumentId, TradingCalendar calendar, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation)
        {
            throw new NotSupportedException();
        }

        public Task<RecentRead<HistoryPayment>> Funding(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
        {
            throw new NotSupportedException();
        }

        public Task<RecentRead<OpenInterestPoint>> OpenInterest(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation, IReadSteps? steps = null)
        {
            throw new NotSupportedException();
        }

        public Task<RecentRead<OpenInterestPoint>> OpenInterestPoints(string instrumentId, TimeSpan interval, DateTimeOffset before, int count, CancellationToken cancellation, IReadSteps? steps = null)
        {
            throw new NotSupportedException();
        }
    }
}
