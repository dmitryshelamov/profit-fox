using Microsoft.Extensions.Logging;

using ProfitFox.Application.Ports.MarketData.Feed;
using ProfitFox.Application.Services.Ideas;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Ideas.Enums;
using ProfitFox.Domain.Services.Ideas;
using ProfitFox.Domain.Services.Positions;
using ProfitFox.Domain.Services.Runs;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Ideas;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.Positions;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Unit.Application.Services.Ideas;

/// <summary>
///     Change add-moex-ideas, tasks 4.1–4.5: the scanner on the shares over a fake feed, a fake history and a fake schedule —
///     spec market-live-feed «Момент закрытия свечи акции» and «Прогрев акции», spec strategy-ideas «Исполнение включённой
///     стратегии на акциях», «Идея по акции», «Срок идеи по акции», «Простой и выходные у идей акций» and «Итог идеи по
///     акции» («Как в прогоне по акциям»). The main session of a weekday is 09:00–18:55 of Moscow with the closing auction to
///     19:00, as the service gives it since 2026-09-14; the windows of 4h are 09–13, 13–17 and 17–19.
/// </summary>
public sealed class ShareIdeaScannerTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);
    private static readonly DateOnly Tuesday = Monday.AddDays(1);
    private static readonly DateOnly Thursday = Monday.AddDays(3);
    private static readonly DateOnly Friday = Monday.AddDays(-3);
    private static readonly TimeSpan H1 = TimeSpan.FromHours(1);
    private static readonly TimeSpan H4 = TimeSpan.FromHours(4);
    private static readonly TradingCalendar Calendar = new TradingCalendar(Weekdays(Monday.AddDays(-30), Monday.AddDays(30), start: "09:00"));

    private static readonly Instrument Sber = Instrument.ShareOf("sber", "SBER", new ShareTerms("uid-sber", "Сбер Банк", 10, 0.01m, ShortEnabled: true));
    private static readonly Instrument Gazp = Instrument.ShareOf("gazp", "GAZP", new ShareTerms("uid-gazp", "Газпром", 10, 0.01m, ShortEnabled: false));

    // Task 4.1: spec market-live-feed «Момент закрытия свечи акции», «Обычное закрытие».
    [Test]
    public async Task A_candle_of_shares_closes_by_the_minute_of_the_shares_before_its_close()
    {
        ScannerRig rig = await Started(Msk(Monday, 12, 30), H1);
        await Shares(rig, Msk(Monday, 12, 30), 30, close: 101, Sber);

        await rig.At(Msk(Monday, 13).AddSeconds(15));

        Idea idea = rig.Ideas.Ideas.Single();
        Assert.That((idea.Symbol, idea.Exchange, idea.Currency, idea.Timeframe, idea.Side, idea.Moment), Is.EqualTo(("SBER", MarketExchange.TInvest, "RUB", H1, EntrySide.Long, Msk(Monday, 13))));
        Assert.That((idea.After, idea.Until), Is.EqualTo((H4, (DateTimeOffset?)Msk(Monday, 17))), "four hours of trading");
        Assert.That(rig.History.FundingAsked, Is.Empty, "a share has no payments to read");
        Assert.That(rig.History.Asked, Has.None.Contains("open-interest"));
    }

    // Task 4.1: «Минута Bybit не в счёт».
    [Test]
    public async Task A_minute_of_a_pair_closes_no_candle_of_shares_and_a_silence_of_two_minutes_does()
    {
        ScannerRig rig = await Started(Msk(Monday, 12, 30), H1, withPairs: true);
        await Shares(rig, Msk(Monday, 12, 30), 29, close: 101, Sber);
        await rig.Minutes("BTCUSDT", Msk(Monday, 12, 30), 31, close: 99);

        await rig.At(Msk(Monday, 13, 1));
        int atOne = rig.Ideas.Ideas.Count(idea => idea.Exchange == MarketExchange.TInvest);
        await rig.At(Msk(Monday, 13, 2).AddSeconds(1));

        Assert.That(atOne, Is.Zero, "a minute after the close, with only the minutes of pairs");
        Assert.That(rig.Ideas.Ideas.Single(idea => idea.Exchange == MarketExchange.TInvest).Moment, Is.EqualTo(Msk(Monday, 13)), "the feed of shares was silent for two minutes");
    }

    // Task 4.1 and 4.3: «Конец дня» and «Свеча конца торгов».
    [Test]
    public async Task The_candle_of_the_end_of_the_day_closes_by_the_silence_after_it_and_gives_no_idea()
    {
        ScannerRig rig = await Started(Msk(Monday, 17, 30), H4, withPairs: true);
        await Shares(rig, Msk(Monday, 17, 30), 85, close: 101, Sber);
        await rig.Minutes("BTCUSDT", Msk(Monday, 17, 30), 92, close: 99);

        await rig.At(Msk(Monday, 19).AddSeconds(15));
        await rig.At(Msk(Monday, 19, 2).AddSeconds(1));

        Assert.That(rig.Ideas.Ideas, Is.Empty, "the order at the candle of 19:00 is refused: the trading ended");
        Assert.That(rig.Scanner.ShareWarmup[H4], Is.GreaterThan(0));
    }

    // Task 4.1: spec strategy-ideas «Исполнение включённой стратегии на акциях», «Все акции» and «Вечером».
    [Test]
    public async Task Every_share_is_computed_and_nothing_in_the_evening()
    {
        ScannerRig rig = await Started(Msk(Monday, 17, 30), H1);
        await Shares(rig, Msk(Monday, 17, 30), 30, close: 101, Sber, Gazp);
        await rig.At(Msk(Monday, 18).AddSeconds(15));
        int atSix = rig.Ideas.Ideas.Count;

        await rig.Scanner.ApplyAsync(new LiveMinute("SBER", Msk(Monday, 19, 59), 80, 80, 80, 80, 10, 800), CancellationToken.None);
        await rig.At(Msk(Monday, 20).AddSeconds(15));
        await rig.At(Msk(Monday, 21).AddSeconds(15));

        Assert.That(atSix, Is.EqualTo(2), "both shares at 18:00");
        Assert.That(rig.Ideas.Ideas.Select(idea => idea.Symbol), Is.EquivalentTo(new[] { "SBER", "GAZP" }));
        Assert.That(rig.Scanner.Book.LastMinuteOf("SBER"), Is.EqualTo(Msk(Monday, 17, 59)), "the minute of the evening session is no data");
    }

    // Task 4.2: spec market-live-feed «Прогрев акции», «Глубина в свечах».
    [Test]
    public async Task The_warm_up_takes_as_many_candles_of_the_main_session_as_its_depth()
    {
        var calendar = new TradingCalendar(Weekdays(new DateOnly(2024, 11, 25), Monday.AddDays(14), start: "09:00"));
        ScannerRig rig = await Started(Msk(Monday, 12, 30), H4, calendar: calendar, settings: new ScannerSettings { WarmupCandles = 500 }, history: calendar);

        Assert.That(rig.Scanner.ShareWarmup[H4], Is.EqualTo(500), "500 candles of 4h of the main session, not those of 2000 wall hours");
        Assert.That(rig.Scanner.Progress, Is.EqualTo((1, 1)));
    }

    // Task 4.2: «Прогрев в середине дня»: at 15:30 the last candle of the warm-up is that of 09–13, and the next one the graph
    // gets is the live candle of 13–17, with nothing between.
    [Test]
    public async Task A_warm_up_in_the_middle_of_the_day_joins_the_live_candles()
    {
        ScannerRig rig = await Started(Msk(Monday, 15, 30), H4);
        IReadOnlyList<HistoryCandle> read = History(Calendar, H4, Msk(Monday, 15, 30));
        await Shares(rig, Msk(Monday, 15, 30), 90, close: 101, Sber);

        await rig.At(Msk(Monday, 17).AddSeconds(15));

        Assert.That(read[^1].CloseTime, Is.EqualTo(Msk(Monday, 13)));
        Assert.That(rig.Ideas.Ideas.Single().Moment, Is.EqualTo(Msk(Monday, 17)), "the candle of 13–17 went to the graph right after that of 09–13");
    }

    // Task 6.2: spec strategy-ideas «Состояние сканера по акциям», «Ночь» and «Лента акций молчит днём».
    [Test]
    public async Task At_night_the_shares_are_closed_to_the_next_open_and_a_silence_in_the_day_is_told()
    {
        ScannerRig rig = await Started(Msk(Tuesday, 2), H1, withPairs: true);
        (bool Open, DateTimeOffset? NextOpen, bool Silent)? night = rig.Scanner.ShareTrading(Msk(Tuesday, 2));
        await Shares(rig, Msk(Tuesday, 12, 25), 1, close: 101, Sber);

        (bool Open, DateTimeOffset? NextOpen, bool Silent)? talking = rig.Scanner.ShareTrading(Msk(Tuesday, 12, 27));
        (bool Open, DateTimeOffset? NextOpen, bool Silent)? silent = rig.Scanner.ShareTrading(Msk(Tuesday, 12, 30));

        Assert.That(night, Is.EqualTo(((bool, DateTimeOffset?, bool)?)(false, Msk(Tuesday, 9), false)), "closed is no warning");
        Assert.That(talking, Is.EqualTo(((bool, DateTimeOffset?, bool)?)(true, null, false)));
        Assert.That(silent, Is.EqualTo(((bool, DateTimeOffset?, bool)?)(true, null, true)), "four minutes without a minute of a share");
        Assert.That(rig.Scanner.Progress, Is.EqualTo((5, 5)), "three pairs and two shares");
    }

    // Found on the real service: a share that trades rarely has windows without a candle, and that is no short history.
    [Test]
    public async Task A_quiet_share_with_fewer_candles_than_windows_is_no_short_history()
    {
        var calendar = new TradingCalendar(Weekdays(new DateOnly(2024, 11, 25), Monday.AddDays(14), start: "09:00"));
        var rig = new ScannerRig(pairs: [], settings: new ScannerSettings { WarmupCandles = 500 }, calendar: calendar);
        rig.Time.SetUtcNow(Msk(Monday, 12, 30));
        rig.History.Candles["sber"] = (interval, before) => [.. History(calendar, interval, before).Where((_, index) => index % 3 == 0)];
        rig.History.ShareMissing["sber"] = 0;
        Guid id = await rig.Enable("close-up", "4h", timeframes: H4);
        await rig.Enabled.SetAsync(new StrategyIdeas(id, false, [H4]), CancellationToken.None);
        await rig.Enabled.SetAsync(new StrategyIdeas(id, true, [H4], MarketExchange.TInvest), CancellationToken.None);
        await rig.Scanner.StartAsync(CancellationToken.None);
        await rig.Scanner.ApplyAsync(new MarketPairs([]) { Shares = [Sber] }, CancellationToken.None);
        await rig.Warm();
        await rig.Warm();

        Assert.That(rig.Scanner.ShareWarmup[H4], Is.EqualTo(500), "a third of the windows traded, none is missing");
    }

    // Task 4.2: «История короче глубины».
    [Test]
    public async Task A_history_shorter_than_the_depth_warms_the_share_with_what_it_has()
    {
        var calendar = new TradingCalendar(Weekdays(new DateOnly(2025, 12, 15), Monday.AddDays(14), start: "09:00"));
        ScannerRig rig = await Started(Msk(Monday, 12, 30), H4, calendar: calendar, settings: new ScannerSettings { WarmupCandles = 1200 }, history: calendar);

        Assert.That(rig.Scanner.ShareWarmup[H4], Is.EqualTo(750), "250 trading days of three windows");
        Assert.That(rig.Scanner.Progress, Is.EqualTo((1, 1)), "the share is warm");
        Assert.That(rig.Scanner.Failures.Failed, Is.Zero);
    }

    // Task 4.2: «Сервис данных догружает».
    [Test]
    public async Task A_share_the_service_still_loads_waits_for_the_retry_and_is_no_failure()
    {
        ScannerRig rig = await Started(Msk(Monday, 12, 30), H1, loading: true);
        int whileLoading = Reads(rig);
        (int, int) waiting = rig.Scanner.Progress;
        int failed = rig.Scanner.Failures.Failed;
        rig.Time.Advance(TimeSpan.FromSeconds(30));
        await rig.Warm();
        int beforeTheRetry = Reads(rig);

        rig.History.Loading.Remove("sber");
        rig.Time.Advance(TimeSpan.FromSeconds(31));
        await rig.Warm();

        Assert.That((waiting, failed), Is.EqualTo(((1, 2), 0)), "GAZP is warm, SBER waits and is no failure");
        Assert.That(beforeTheRetry, Is.EqualTo(whileLoading), "not asked again before a minute");
        Assert.That(Reads(rig), Is.GreaterThan(beforeTheRetry), "asked again after a minute");
        Assert.That(rig.Scanner.Failures.Failed, Is.Zero);
        Assert.That(rig.Scanner.Progress, Is.EqualTo((2, 2)));
    }

    // Task 4.3: spec strategy-ideas «Идея по акции», «Идея по SBER».
    [Test]
    public async Task An_idea_of_SBER_on_4h_at_13_has_four_hours_of_trading()
    {
        ScannerRig rig = await Started(Msk(Monday, 12, 30), H4);
        await Shares(rig, Msk(Monday, 12, 30), 30, close: 101, Sber);

        await rig.At(Msk(Monday, 13).AddSeconds(15));

        Idea idea = rig.Ideas.Ideas.Single();
        Assert.That((idea.Symbol, idea.Exchange, idea.Currency, idea.Timeframe, idea.Side, idea.Moment, idea.After, idea.Stop), Is.EqualTo(("SBER", MarketExchange.TInvest, "RUB", H4, EntrySide.Long, Msk(Monday, 13), H4, (double?)0.02)));
    }

    // Task 4.3: «Шорт запрещён» and «Шорт разрешён».
    [Test]
    public async Task A_short_is_an_idea_only_on_a_share_that_may_be_shorted()
    {
        ScannerRig rig = await Started(Msk(Monday, 12, 30), H1, side: "short");
        await Shares(rig, Msk(Monday, 12, 30), 30, close: 101, Sber, Gazp);

        await rig.At(Msk(Monday, 13).AddSeconds(15));

        Assert.That(rig.Ideas.Ideas.Select(idea => (idea.Symbol, idea.Side)), Is.EqualTo(new[] { ("SBER", EntrySide.Short) }));
    }

    // Task 4.3: «Расписание не дошло до конца срока» and «Расписание дошло».
    [Test]
    public async Task The_end_of_a_long_time_comes_when_the_schedule_reaches_it()
    {
        var known = new TradingCalendar(Weekdays(Monday.AddDays(-30), Monday.AddDays(5), start: "09:00"));
        ScannerRig rig = await Started(Msk(Monday, 12, 30), H1, calendar: known, after: "90h");
        await Shares(rig, Msk(Monday, 12, 30), 30, close: 101, Sber);
        await rig.At(Msk(Monday, 13).AddSeconds(15));
        Idea idea = rig.Ideas.Ideas.Single();
        DateTimeOffset? before = idea.Until;

        rig.Calendars!.Current = Calendar;
        await rig.At(Msk(Monday, 13, 2));

        Assert.That(before, Is.Null, "nine trading days, the schedule knows the week");
        Assert.That(idea.Until, Is.EqualTo(Calendar.Add(Msk(Monday, 13), TimeSpan.FromHours(90))));
        Assert.That(idea.State, Is.EqualTo(IdeaState.Open));
    }

    // Task 4.3: spec strategy-ideas «Исполнение включённой стратегии на акциях», «Версия с фандингом».
    [Test]
    public async Task A_version_with_the_funding_rate_gives_no_idea_of_a_share_and_the_journal_says_so()
    {
        ScannerRig rig = await Started(Msk(Monday, 12, 30), H1, funding: true);
        await Shares(rig, Msk(Monday, 12, 30), 30, close: 101, Sber);

        await rig.At(Msk(Monday, 13).AddSeconds(15));

        Assert.That(rig.Ideas.Ideas, Is.Empty);
        Assert.That(rig.Log.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message), Has.Some.Contains("funding-short").And.Contains("shares"));
    }

    // Task 4.4: spec strategy-ideas «Простой и выходные у идей акций», «Стенд стоял в выходные».
    [Test]
    public async Task An_idea_of_a_share_lives_through_an_idle_weekend()
    {
        Idea idea = Open(Msk(Friday, 18), computedUntil: Msk(Friday, 18, 59));
        ScannerRig rig = await Started(Msk(Monday, 9).AddSeconds(5), H1, open: idea);

        await SharesAt(rig, Msk(Monday, 9), 3, 300, Sber);
        await rig.At(Msk(Monday, 9, 3).AddSeconds(15));

        Assert.That(idea.State, Is.EqualTo(IdeaState.Open));
        Assert.That(idea.ComputedUntil, Is.EqualTo(Msk(Monday, 9, 2)), "walked on from the open of Monday");
    }

    // Task 4.4: «Стенд стоял в торговый день».
    [Test]
    public async Task An_idea_of_a_share_is_excluded_when_the_bench_missed_a_trading_day()
    {
        Idea idea = Open(Msk(Monday, 12), computedUntil: Msk(Tuesday, 9, 59), after: TimeSpan.FromHours(40));
        ScannerRig rig = await Started(Msk(Thursday, 10).AddSeconds(5), H1, open: idea);

        await rig.At(Msk(Thursday, 10).AddSeconds(30));

        Assert.That((idea.State, idea.Excluded), Is.EqualTo((IdeaState.Excluded, IdeaCycle.NoData)));
    }

    // Task 4.4: «Акцию сняли с торгов».
    [Test]
    public async Task An_idea_of_a_share_that_left_the_set_is_excluded()
    {
        Idea idea = Open(Msk(Monday, 12), computedUntil: Msk(Monday, 12, 20));
        ScannerRig rig = await Started(Msk(Monday, 12, 30), H1, open: idea);

        await rig.Scanner.ApplyAsync(new MarketPairs([]) { Shares = [Gazp] }, CancellationToken.None);
        await rig.At(Msk(Monday, 12, 31));

        Assert.That((idea.State, idea.Excluded), Is.EqualTo((IdeaState.Excluded, IdeaCycle.Delisted)));
    }

    // Task 4.4: spec strategy-ideas «Итог идеи по акции», «Стоп вечером не срабатывает».
    [Test]
    public async Task A_fall_through_the_stop_in_the_evening_does_not_close_the_idea()
    {
        Idea idea = Open(Msk(Monday, 16), computedUntil: Msk(Monday, 18, 59), entry: 300, stop: 0.02);
        ScannerRig rig = await Started(Msk(Monday, 19, 30), H1, open: idea);

        await rig.Scanner.ApplyAsync(new LiveMinute("SBER", Msk(Monday, 20), 280, 280, 280, 280, 10, 2800), CancellationToken.None);
        await rig.At(Msk(Monday, 20, 1));
        rig.Time.SetUtcNow(Msk(Tuesday, 9, 1));
        await SharesAt(rig, Msk(Tuesday, 9), 1, 299, Sber);
        await rig.At(Msk(Tuesday, 9, 1).AddSeconds(15));

        Assert.That((idea.State, idea.ExitTime), Is.EqualTo((IdeaState.Open, (DateTimeOffset?)null)));
    }

    // Task 3.2: spec strategy-ideas «Результат сейчас при закрытых торгах», «Ночью».
    [Test]
    public async Task At_night_the_result_now_is_that_of_the_last_minute_of_the_session()
    {
        Idea idea = Open(Msk(Monday, 16), computedUntil: null, entry: null);
        ScannerRig rig = await Started(Msk(Monday, 18), H1, open: idea);
        await Shares(rig, Msk(Monday, 18), 60, close: 303, Sber);
        await rig.At(Msk(Monday, 19).AddSeconds(15));
        double? evening = idea.Now;

        await rig.At(Msk(Monday, 23));

        Assert.That(idea.NowAt, Is.EqualTo(Msk(Monday, 19)), "by the close of the minute of 18:59");
        Assert.That(idea.Now, Is.EqualTo(evening));
        Assert.That(idea.State, Is.EqualTo(IdeaState.Open));
    }

    // Task 4.5: spec strategy-ideas «Итог идеи по акции», «Как в прогоне по акциям»: long and short, by the time through a
    // night, by the stop at a gap and by the target.
    [TestCase("long", 0.0, 0.0, "time")]
    [TestCase("short", 0.0, 0.0, "time")]
    [TestCase("long", 0.02, 0.0, "stop")]
    [TestCase("short", 0.0, 0.01, "target")]
    public async Task An_idea_of_a_share_is_the_trade_of_a_backtest_of_shares(string side, double stop, double target, string reason)
    {
        ScannerRig rig = await Started(Msk(Monday, 16, 30), H1, side: side, stop: stop > 0 ? (decimal)stop : null, target: target > 0 ? (decimal)target : null);
        await Shares(rig, Msk(Monday, 16, 30), 30, close: 101, Sber);
        await rig.At(Msk(Monday, 17).AddSeconds(15));
        // The rest of Monday at 101, and on Tuesday a gap down to 97 at the open, then flat.
        await SharesAt(rig, Msk(Monday, 17), 120, 101, Sber);
        await rig.At(Msk(Monday, 19, 3));
        rig.Time.SetUtcNow(Msk(Tuesday, 9));
        await SharesAt(rig, Msk(Tuesday, 9), 180, 97, Sber);
        await rig.At(Msk(Tuesday, 12, 5));

        Idea idea = rig.Ideas.Ideas.Single();
        CycleOutcome trade = Backtest(rig, idea);
        Assert.That(trade.Status, Is.EqualTo(TradeStatus.Ok));
        Assert.That((idea.State, idea.ExitReason.ToString().ToLowerInvariant()), Is.EqualTo((IdeaState.Closed, reason)));
        Assert.That((idea.EntryPrice, idea.EntryTime), Is.EqualTo(((double?)trade.Fills[0].Price, (DateTimeOffset?)trade.Fills[0].Moment)));
        Assert.That(idea.ExitTime, Is.EqualTo(trade.Fills[^1].Moment));
        Assert.That(idea.Result, Is.EqualTo(trade.Net).Within(1e-15));
        Assert.That(idea.ResultRub, Is.EqualTo(trade.NetAmount).Within(1e-12));
    }

    // A trade of a backtest of shares at the moment of the idea, by its plan, over the minutes the feed told, in the
    // trading time and with the costs of a share.
    private static CycleOutcome Backtest(ScannerRig rig, Idea idea)
    {
        DateTimeOffset from = idea.Moment;
        DateTimeOffset to = Msk(Tuesday, 19);
        HistoryCandle[] minutes =
        [
            .. rig.Told.Where(minute => minute.Symbol == idea.Symbol && minute.OpenTime >= from && minute.OpenTime < to)
                .GroupBy(minute => minute.OpenTime).Select(same => same.Last()).OrderBy(minute => minute.OpenTime)
                .Select(minute => new HistoryCandle(minute.OpenTime, ScannerRig.Text(minute.Open), ScannerRig.Text(minute.High), ScannerRig.Text(minute.Low), ScannerRig.Text(minute.Close), "1", null, null))
        ];
        MinutePath path = MinutePaths.Build(from, to, new HistoryRead<HistoryCandle>([new TimeRange(from, to)], minutes), new HistoryRead<HistoryPayment>([], []), Calendar);
        return CycleRun.Simulate(path, idea.Moment, IdeaBirth.Plan(idea), TradeCosts.For(MarketExchange.TInvest, ShareCosts.Default), (double)idea.Size, calendar: Calendar);
    }

    // A rig at <paramref name="now" /> with the shares SBER and GAZP, no pairs unless asked, and close-up enabled on the
    // shares only on the timeframe, warmed up.
    private static async Task<ScannerRig> Started(
        DateTimeOffset now,
        TimeSpan timeframe,
        bool withPairs = false,
        TradingCalendar? calendar = null,
        ScannerSettings? settings = null,
        TradingCalendar? history = null,
        bool loading = false,
        string side = "long",
        string after = "4h",
        decimal? stop = 0.02m,
        decimal? target = null,
        bool funding = false,
        Idea? open = null)
    {
        var rig = new ScannerRig(pairs: withPairs ? null : [], settings: settings, calendar: calendar ?? Calendar);
        rig.Time.SetUtcNow(now);
        if (open is not null)
        {
            rig.Ideas.Ideas.Add(open);
        }

        TradingCalendar windows = history ?? Calendar;
        foreach (Instrument share in new[] { Sber, Gazp })
        {
            rig.History.Candles[share.Id] = (interval, before) => History(windows, interval, before);
        }

        if (loading)
        {
            rig.History.Loading.Add("sber");
        }

        Guid id = funding
            ? await rig.EnableFunding("funding-short", after, timeframes: timeframe)
            : await rig.Enable("close-up", after, side: side, stop: stop, target: target, timeframes: timeframe);
        await rig.Enabled.SetAsync(new StrategyIdeas(id, false, [timeframe]), CancellationToken.None);
        await rig.Enabled.SetAsync(new StrategyIdeas(id, true, [timeframe], MarketExchange.TInvest), CancellationToken.None);
        await rig.Scanner.StartAsync(CancellationToken.None);
        await rig.Scanner.ApplyAsync(new MarketPairs(withPairs ? rig.Instruments : []) { Shares = history is null ? [Sber, Gazp] : [Sber] }, CancellationToken.None);
        await rig.Warm();
        await rig.Warm();
        return rig;
    }

    // Every window of the calendar of the timeframe closed by the moment, from its first day, closing at 99.
    private static IReadOnlyList<HistoryCandle> History(TradingCalendar calendar, TimeSpan interval, DateTimeOffset before)
    {
        return
        [
            .. calendar.Windows(TradingCalendar.MidnightOf(calendar.FirstDay!.Value), before, interval)
                .Select(window => new HistoryCandle(window.From, "99", "100", "98", "99", "10", Turnover: null, BuyVolume: null) { CloseTime = window.Until })
        ];
    }

    // Minutes of the shares that open at 100 and close at <paramref name="close" />.
    private static async Task Shares(ScannerRig rig, DateTimeOffset from, int count, decimal close, params Instrument[] shares)
    {
        foreach (Instrument share in shares)
        {
            await rig.Minutes(share.Symbol, from, count, close);
        }
    }

    // Flat minutes of the shares at <paramref name="price" />.
    private static async Task SharesAt(ScannerRig rig, DateTimeOffset from, int count, decimal price, params Instrument[] shares)
    {
        foreach (Instrument share in shares)
        {
            await rig.Minutes(share.Symbol, from, count, price, open: price);
        }
    }

    private static int Reads(ScannerRig rig)
    {
        return rig.History.Asked.Count(asked => asked == "share-candles sber");
    }

    // An open idea of SBER of close-up on 1h, long, for four hours of trading, counted up to a minute.
    private static Idea Open(DateTimeOffset moment, DateTimeOffset? computedUntil, double? entry = 300, double? stop = null, TimeSpan? after = null)
    {
        TimeSpan time = after ?? H4;
        return new Idea
        {
            Id = Guid.NewGuid(),
            StrategyId = Guid.NewGuid(),
            StrategyName = "close-up",
            StrategyVersion = 4,
            Timeframe = H1,
            Symbol = "SBER",
            Exchange = MarketExchange.TInvest,
            Side = EntrySide.Long,
            Moment = moment,
            Size = 1000,
            After = time,
            Until = Calendar.Add(moment, time),
            Stop = stop,
            CandleClose = 300,
            EntryRaw = entry,
            EntryPrice = entry,
            EntryTime = entry is null ? null : moment,
            LastClose = entry,
            ComputedUntil = computedUntil
        };
    }

}
