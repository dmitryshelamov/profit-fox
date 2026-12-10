using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Queries.Market;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Tests.Unit.Application.Services.Market;

namespace ProfitFox.Tests.Unit.Application.Queries.Market;

/// <summary>
///     Change redesign-pair-page, task 6.3: the long/short ratio of a pair — its last point and its change in the ten windows
///     (spec pair-long-short «Изменение доли лонгов в окне», «Пара без доли лонгов»), the ratio of every candle of a page of
///     the chart («Доля лонгов по свечам») — for a share nothing, and the answer kept 60 seconds (design.md, decision 6).
/// </summary>
public sealed class GetPairLongShortQueryHandlerTests
{
    private static readonly DateTimeOffset Today = new DateTimeOffset(2026, 11, 22, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Step = TimeSpan.FromMinutes(5);

    private static DateTimeOffset At(int hour, int minute)
    {
        return Today.AddHours(hour).AddMinutes(minute);
    }

    // Scenario «Лонгов стало больше»: the last point 0.5812, the last one not later than the start of the window of 4 hours
    // 0.5604 — the change of the window is +2.08 points.
    [Test]
    public async Task The_change_of_a_window_is_from_the_last_point_not_later_than_its_start()
    {
        var history = new RatioHistory(Every(At(9, 0), At(14, 35), time => time <= At(10, 35) ? 0.5604m : 0.5812m));
        (GetPairLongShortQueryHandler handler, _) = Handler(history, At(14, 37));

        PairLongShortInternal? ratio = await handler.Handle(new GetPairLongShortQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(ratio!.Last, Is.EqualTo(new LongShortPoint(At(14, 35), 0.5812m, 1 - 0.5812m)));
        Assert.That(ratio.Windows.Select(window => window.Minutes), Is.EqualTo(PairWindowLengths));
        Assert.That(ratio.Windows.Single(window => window.Minutes == 240).Change, Is.EqualTo(0.0208m));
        Assert.That(ratio.Windows.Single(window => window.Minutes == 60).Change, Is.EqualTo(0m));
        Assert.That(history.Windows.Single(), Is.EqualTo((At(14, 37) - TimeSpan.FromHours(24) - TimeSpan.FromMinutes(15), At(14, 37))));
    }

    // Scenario «Окно короче шага точек».
    [Test]
    public async Task The_window_of_5_minutes_is_from_the_point_of_14_30_when_it_is_14_37()
    {
        var history = new RatioHistory([Point(At(14, 30), 0.57m), Point(At(14, 35), 0.58m)]);
        (GetPairLongShortQueryHandler handler, _) = Handler(history, At(14, 37));

        PairLongShortInternal? ratio = await handler.Handle(new GetPairLongShortQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(ratio!.Windows.Single(window => window.Minutes == 5).Change, Is.EqualTo(0.01m));
        Assert.That(ratio.Windows.Single(window => window.Minutes == 60).Change, Is.Null, "no point at or 15 minutes after the start");
    }

    // Spec «Изменение доли лонгов в окне»: without a point at the start, the first point not later than 15 minutes after it.
    [TestCase(10, 0.02)]
    [TestCase(20, null)]
    public async Task Without_a_point_at_the_start_the_window_is_from_the_first_point_15_minutes_after_it(int late, double? change)
    {
        DateTimeOffset start = At(14, 37) - TimeSpan.FromHours(4);
        var history = new RatioHistory(Every(start.AddMinutes(late), At(14, 35), time => time < At(14, 0) ? 0.56m : 0.58m));
        (GetPairLongShortQueryHandler handler, _) = Handler(history, At(14, 37));

        PairLongShortInternal? ratio = await handler.Handle(new GetPairLongShortQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(ratio!.Windows.Single(window => window.Minutes == 240).Change, Is.EqualTo((decimal?)change));
    }

    // Change redesign-pair-page, review of group 6: the rule of the cover of the windows of the open interest — a window with
    // no point inside it, or whose points cover less than half of it, has no change.
    [TestCase("14:38", 5, new[] { "14:20", "14:25", "14:30" }, null, TestName = "5 minutes at 14:38, the newest point of 14:30 out of the window")]
    [TestCase("14:37", 15, new[] { "14:20", "14:24" }, null, TestName = "15 minutes, points 4 minutes apart")]
    [TestCase("14:37", 15, new[] { "14:20", "14:35" }, 0.01, TestName = "15 minutes, points of 14:20 and 14:35")]
    [TestCase("14:37", 5, new[] { "13:30", "14:35" }, null, TestName = "5 minutes at 14:37, the point at the start of 13:30 older than the start by more than 15 minutes")]
    public async Task The_change_of_a_window_needs_a_point_inside_it_and_half_the_window_covered(string now, int minutes, string[] times, double? change)
    {
        static DateTimeOffset Time(string clock) => At(int.Parse(clock[..2], System.Globalization.CultureInfo.InvariantCulture), int.Parse(clock[3..], System.Globalization.CultureInfo.InvariantCulture));
        var history = new RatioHistory([.. times.Select((time, index) => Point(Time(time), 0.57m + (index == times.Length - 1 ? 0.01m : 0m)))]);
        (GetPairLongShortQueryHandler handler, _) = Handler(history, Time(now));

        PairLongShortInternal? ratio = await handler.Handle(new GetPairLongShortQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(ratio!.Windows.Single(window => window.Minutes == minutes).Change, Is.EqualTo((decimal?)change));
    }

    // Scenario «Лента отстала».
    [Test]
    public async Task A_last_point_of_40_minutes_ago_leaves_every_window_empty()
    {
        var history = new RatioHistory(Every(At(0, 0), At(13, 57), _ => 0.58m));
        (GetPairLongShortQueryHandler handler, _) = Handler(history, At(14, 37));

        PairLongShortInternal? ratio = await handler.Handle(new GetPairLongShortQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(ratio!.Last!.Time, Is.EqualTo(At(13, 55)));
        Assert.That(ratio.Windows.Select(window => window.Change), Is.All.Null);
    }

    // Scenario «Контракт на акцию» of «Пара без доли лонгов»: no point, the ten windows empty.
    [Test]
    public async Task A_pair_without_points_has_no_last_point_and_empty_windows()
    {
        (GetPairLongShortQueryHandler handler, _) = Handler(new RatioHistory([]), At(14, 37));

        PairLongShortInternal? ratio = await handler.Handle(new GetPairLongShortQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(ratio!.Last, Is.Null);
        Assert.That(ratio.Windows, Has.Count.EqualTo(10));
        Assert.That(ratio.Windows.Select(window => window.Change), Is.All.Null);
    }

    // Scenario «Акция» of «Доля лонгов в ответе API»: no point and no windows, and the service is not asked.
    [Test]
    public async Task A_share_has_no_point_and_no_windows()
    {
        var history = new RatioHistory(Every(At(0, 0), At(14, 35), _ => 0.58m));
        var clock = new FakeTimeProvider(At(14, 37));
        var catalog = new ChartPairsTests.CountedCatalog("SOLUSDT") { ShareSymbols = ["SBER"] };
        var handler = new GetPairLongShortQueryHandler(new ChartPairs(catalog, clock), history, clock, new AnswerMemory(clock));

        PairLongShortInternal? ratio = await handler.Handle(new GetPairLongShortQuery("SBER"), CancellationToken.None);

        Assert.That((ratio!.Last, ratio.Windows.Count), Is.EqualTo(((LongShortPoint?)null, 0)));
        Assert.That(history.Windows, Is.Empty);
    }

    [Test]
    public async Task A_pair_outside_the_set_has_no_answer()
    {
        (GetPairLongShortQueryHandler handler, _) = Handler(new RatioHistory([]), At(14, 37));

        Assert.That(await handler.Handle(new GetPairLongShortQuery("NOSUCHUSDT"), CancellationToken.None), Is.Null);
    }

    // Design.md, decision 6: the answer of a pair is kept 60 seconds; one read serves the requests that come while it goes.
    [Test]
    public async Task The_answer_of_a_pair_is_kept_60_seconds_and_one_read_serves_those_who_wait()
    {
        var history = new RatioHistory(Every(At(0, 0), At(14, 35), _ => 0.58m)) { Gate = new TaskCompletionSource() };
        (GetPairLongShortQueryHandler handler, FakeTimeProvider clock) = Handler(history, At(14, 37));

        Task<PairLongShortInternal?> first = handler.Handle(new GetPairLongShortQuery("SOLUSDT"), CancellationToken.None);
        Task<PairLongShortInternal?> second = handler.Handle(new GetPairLongShortQuery("SOLUSDT"), CancellationToken.None);
        await history.Asked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        history.Gate.SetResult();
        await Task.WhenAll(first, second);
        clock.Advance(TimeSpan.FromSeconds(59));
        await handler.Handle(new GetPairLongShortQuery("SOLUSDT"), CancellationToken.None);
        Assert.That(history.Windows, Has.Count.EqualTo(1));

        clock.Advance(TimeSpan.FromSeconds(2));
        await handler.Handle(new GetPairLongShortQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(history.Windows, Has.Count.EqualTo(2));
    }

    // Design.md, decision 6: a failure is kept no longer than 5 seconds.
    [Test]
    public async Task A_failure_is_kept_5_seconds()
    {
        var history = new RatioHistory([]) { Failure = new HistoryUnavailableException("the service did not answer") };
        (GetPairLongShortQueryHandler handler, FakeTimeProvider clock) = Handler(history, At(14, 37));

        Assert.That(async () => await handler.Handle(new GetPairLongShortQuery("SOLUSDT"), CancellationToken.None), Throws.InstanceOf<HistoryUnavailableException>());
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.That(async () => await handler.Handle(new GetPairLongShortQuery("SOLUSDT"), CancellationToken.None), Throws.InstanceOf<HistoryUnavailableException>());
        Assert.That(history.Windows, Has.Count.EqualTo(1));

        history.Failure = null;
        clock.Advance(TimeSpan.FromSeconds(2));
        PairLongShortInternal? ratio = await handler.Handle(new GetPairLongShortQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(ratio, Is.Not.Null);
        Assert.That(history.Windows, Has.Count.EqualTo(2));
    }

    // Scenario «Час» of «Доля лонгов по свечам»: the last point inside the candle of 14:00 on 1h, 0.5731.
    [Test]
    public async Task The_ratio_of_a_candle_is_its_last_point_inside_it()
    {
        var history = new RatioHistory(Every(At(12, 0), At(15, 10), time => time == At(14, 55) ? 0.5731m : 0.55m));
        GetPairChartLongShortQueryHandler handler = ChartHandler(history, At(15, 12), out _);

        PairChartLongShortInternal? chart = await handler.Handle(new GetPairChartLongShortQuery("SOLUSDT", "1h", null), CancellationToken.None);

        Assert.That(chart!.Loading, Is.False);
        // The window of the page of candles: the 500 closed candles before the end; the candle of 15:00 is not closed.
        Assert.That(chart.Points.Select(point => point.Time), Is.EqualTo(new[] { At(12, 0), At(13, 0), At(14, 0) }));
        Assert.That(chart.Points.Single(point => point.Time == At(14, 0)).Long, Is.EqualTo(0.5731m));
        Assert.That(history.Windows.Single(), Is.EqualTo((At(15, 0) - (TimeSpan.FromHours(1) * GetPairChartQueryHandler.Page), At(15, 0))));
    }

    // A candle without points has no value; a page that ends earlier reads its own window. Spec «Глубже года»: the service
    // keeps a year, so the candles before have no points.
    [Test]
    public async Task A_page_before_reads_the_window_of_its_candles()
    {
        var history = new RatioHistory([Point(At(10, 5).AddDays(-1), 0.6m), Point(At(10, 5), 0.7m)]);
        GetPairChartLongShortQueryHandler handler = ChartHandler(history, At(15, 12), out _);

        PairChartLongShortInternal? chart = await handler.Handle(new GetPairChartLongShortQuery("SOLUSDT", "1d", At(0, 0)), CancellationToken.None);

        Assert.That(chart!.Points, Is.EqualTo(new[] { new LongShortPoint(Today.AddDays(-1), 0.6m, 0.4m) }));
        Assert.That(history.Windows.Single().To, Is.EqualTo(At(0, 0)));
        Assert.That(history.Windows.Single().From, Is.EqualTo(At(0, 0) - (TimeSpan.FromDays(1) * GetPairChartQueryHandler.Page)));
    }

    [Test]
    public async Task The_chart_of_a_share_has_no_points()
    {
        var history = new RatioHistory([Point(At(10, 5), 0.6m)]);
        var clock = new FakeTimeProvider(At(14, 37));
        var catalog = new ChartPairsTests.CountedCatalog("SOLUSDT") { ShareSymbols = ["SBER"] };
        var handler = new GetPairChartLongShortQueryHandler(new ChartPairs(catalog, clock), history, clock, new AnswerMemory(clock));

        PairChartLongShortInternal? chart = await handler.Handle(new GetPairChartLongShortQuery("SBER", "1h", null), CancellationToken.None);

        Assert.That(chart!.Points, Is.Empty);
        Assert.That(history.Windows, Is.Empty);
    }

    [Test]
    public async Task A_page_whose_ratio_is_loading_says_so_and_is_not_kept()
    {
        var history = new RatioHistory([]) { Loading = true };
        GetPairChartLongShortQueryHandler handler = ChartHandler(history, At(14, 37), out FakeTimeProvider clock);

        PairChartLongShortInternal? chart = await handler.Handle(new GetPairChartLongShortQuery("SOLUSDT", "1h", null), CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(6));
        await handler.Handle(new GetPairChartLongShortQuery("SOLUSDT", "1h", null), CancellationToken.None);

        Assert.That(chart!.Loading, Is.True);
        Assert.That(history.Windows, Has.Count.EqualTo(2), "a page that loads is asked again in 5 seconds, not kept a minute");
    }

    private static readonly int[] PairWindowLengths = [5, 15, 30, 60, 240, 480, 720, 960, 1200, 1440];

    private static (GetPairLongShortQueryHandler Handler, FakeTimeProvider Clock) Handler(IRecentHistory history, DateTimeOffset now)
    {
        var clock = new FakeTimeProvider(now);
        return (new GetPairLongShortQueryHandler(new ChartPairs(new ChartPairsTests.CountedCatalog("SOLUSDT"), clock), history, clock, new AnswerMemory(clock)), clock);
    }

    private static GetPairChartLongShortQueryHandler ChartHandler(IRecentHistory history, DateTimeOffset now, out FakeTimeProvider clock)
    {
        clock = new FakeTimeProvider(now);
        return new GetPairChartLongShortQueryHandler(new ChartPairs(new ChartPairsTests.CountedCatalog("SOLUSDT"), clock), history, clock, new AnswerMemory(clock));
    }

    private static LongShortPoint Point(DateTimeOffset time, decimal share)
    {
        return new LongShortPoint(time, share, 1 - share);
    }

    private static List<LongShortPoint> Every(DateTimeOffset from, DateTimeOffset until, Func<DateTimeOffset, decimal> share)
    {
        List<LongShortPoint> points = [];
        for (DateTimeOffset time = from; time <= until; time += Step)
        {
            points.Add(Point(time, share(time)));
        }

        return points;
    }

    // The points of the ratio as the service keeps them; it records the windows asked.
    private sealed class RatioHistory(IReadOnlyList<LongShortPoint> points) : IRecentHistory
    {
        public List<(DateTimeOffset From, DateTimeOffset To)> Windows { get; } = [];

        public TaskCompletionSource? Gate { get; init; }

        public TaskCompletionSource Asked { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public Exception? Failure { get; set; }

        public bool Loading { get; init; }

        public async Task<RecentRead<LongShortPoint>> LongShortPoints(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
        {
            lock (Windows)
            {
                Windows.Add((from, to));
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

            return Loading ? RecentRead<LongShortPoint>.StillLoading : new RecentRead<LongShortPoint>(Loading: false, [.. points.Where(point => point.Time >= from && point.Time < to)]);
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
