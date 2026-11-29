using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Infrastructure.Clients.MarketData;
using ProfitFox.Tests.Integration.MarketData;
using ProfitFox.Tests.Shared.Logging;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.MarketData;

/// <summary>
///     Change add-moex-shares, task 2.2: spec trading-calendar «Расписание основной сессии» and «День без расписания» over the
///     schedule of the fake market-data service — the days it gives in windows of at most 366 days, kept in memory, read again
///     after an hour, the calendar before kept when a read fails.
/// </summary>
public sealed class TradingScheduleClientTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);

    private static readonly TInvestSettings On = new TInvestSettings(Enabled: true, HistoryStart: new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));

    [Test]
    public async Task An_ordinary_day_has_its_trading_to_18_55_and_its_session_to_19_00()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Schedule.Add(new FakeScheduleDay(Session(Monday)));

        TradingCalendar calendar = await Client(server).Get(MarketExchange.TInvest, CancellationToken.None);

        MainSession session = calendar.SessionOf(Monday)!;
        Assert.That(session.Start, Is.EqualTo(Msk(Monday, 10)));
        Assert.That(session.End, Is.EqualTo(Msk(Monday, 18, 55)));
        Assert.That(session.ClosingAuctionEnd, Is.EqualTo(Msk(Monday, 19)));
    }

    [Test]
    public async Task A_day_off_and_a_day_with_only_the_weekend_session_have_no_main_session()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Schedule.Add(new FakeScheduleDay(Closed(new DateOnly(2026, 11, 29))));
        server.Data.Schedule.Add(new FakeScheduleDay(Closed(new DateOnly(2026, 12, 5))));

        TradingCalendar calendar = await Client(server).Get(MarketExchange.TInvest, CancellationToken.None);

        Assert.That(calendar.Knows(new DateOnly(2026, 11, 29)) && calendar.SessionOf(new DateOnly(2026, 11, 29)) is null, Is.True);
        Assert.That(calendar.Contains(Msk(2026, 12, 5, 12)), Is.False, "the weekend session 09:50–19:00 is not the main one");
    }

    [Test]
    public async Task A_holiday_with_the_main_session_is_a_trading_day()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Schedule.Add(new FakeScheduleDay(Session(new DateOnly(2026, 11, 4))));

        TradingCalendar calendar = await Client(server, On with { HistoryStart = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero) }).Get(MarketExchange.TInvest, CancellationToken.None);

        Assert.That(calendar.Contains(Msk(2026, 11, 4, 12)), Is.True);
    }

    [Test]
    public async Task The_hours_of_a_day_before_the_change_are_those_of_the_schedule()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        var before = new DateOnly(2026, 3, 20);
        server.Data.Schedule.Add(new FakeScheduleDay(Session(before, "10:00", "18:40", "18:50")));
        server.Data.Schedule.Add(new FakeScheduleDay(Session(new DateOnly(2026, 3, 23))));

        TradingCalendar calendar = await Client(server, On with { HistoryStart = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero) }).Get(MarketExchange.TInvest, CancellationToken.None);

        Assert.That(calendar.SessionOf(before)!.ClosingAuctionEnd, Is.EqualTo(Msk(before, 18, 50)));
        Assert.That(calendar.SessionOf(new DateOnly(2026, 3, 23))!.ClosingAuctionEnd, Is.EqualTo(Msk(2026, 3, 23, 19)));
    }

    [Test]
    public async Task A_day_the_answer_leaves_out_is_not_known()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Schedule.Add(new FakeScheduleDay(Session(Monday)));

        TradingCalendar calendar = await Client(server).Get(MarketExchange.TInvest, CancellationToken.None);

        Assert.That(calendar.Knows(Monday.AddDays(1)), Is.False);
        Assert.That(calendar.Contains(Msk(Monday.AddDays(1), 12)), Is.False);
    }

    [Test]
    public async Task A_long_history_is_read_in_windows_of_at_most_366_days()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        var start = new DateOnly(2024, 6, 1);
        server.Data.Schedule.AddRange(Weekdays(start, Monday.AddDays(7)).Select(day => new FakeScheduleDay(day)));

        TradingCalendar calendar = await Client(server, On with { HistoryStart = new DateTimeOffset(2024, 6, 1, 0, 0, 0, TimeSpan.Zero) }).Get(MarketExchange.TInvest, CancellationToken.None);

        Assert.That(server.Data.ScheduleQueries, Has.Count.EqualTo(3), "two and a half years");
        Assert.That(calendar.FirstDay, Is.EqualTo(start));
        Assert.That(calendar.LastDay, Is.EqualTo(Monday.AddDays(6)));
        Assert.That(calendar.Days, Has.Count.EqualTo(Monday.AddDays(7).DayNumber - start.DayNumber), "no day falls between two windows");
    }

    // Change add-moex-shares, second round, finding 1: «from» and «to» are both in the answer, so the windows follow each other
    // without a shared day.
    [Test]
    public async Task The_windows_follow_each_other_without_a_shared_day()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        var start = new DateOnly(2024, 6, 1);
        server.Data.Schedule.AddRange(Weekdays(start, Monday.AddDays(7)).Select(day => new FakeScheduleDay(day)));

        await Client(server, On with { HistoryStart = new DateTimeOffset(2024, 6, 1, 0, 0, 0, TimeSpan.Zero) }).Get(MarketExchange.TInvest, CancellationToken.None);

        (DateOnly From, DateOnly To)[] windows = [.. server.Data.ScheduleQueries.Select(Window)];
        Assert.That(windows[0].From, Is.EqualTo(start));
        Assert.That(windows[^1].To, Is.EqualTo(Monday.AddDays(14)));
        Assert.That(windows.All(window => window.To.DayNumber - window.From.DayNumber + 1 <= TradingScheduleClient.MaxDays), Is.True);
        Assert.That(windows.Zip(windows.Skip(1)).All(pair => pair.Second.From == pair.First.To.AddDays(1)), Is.True, string.Join(", ", windows));
    }

    [Test]
    public void An_object_with_the_days_inside_is_not_a_schedule()
    {
        const string Wrapped = """{ "days": [ { "date": "2026-11-30", "mainSession": null, "source": "calendar" } ] }""";

        Assert.Throws<HistoryUnavailableException>(() => TradingScheduleClient.Parse(Wrapped));
    }

    [Test]
    public void A_day_of_the_answer_of_the_service_is_read_with_its_moments_of_UTC()
    {
        const string Answer =
            """
            [
              { "date": "2026-11-30", "mainSession": { "start": "2026-11-30T07:00:00+00:00", "end": "2026-11-30T15:50:00+00:00", "closingAuctionEnd": "2026-11-30T16:00:00+00:00" }, "source": "exchange" },
              { "date": "2026-12-05", "mainSession": null, "source": "calendar" }
            ]
            """;

        IReadOnlyList<TradingDay> days = TradingScheduleClient.Parse(Answer);

        Assert.That(days[0].Session, Is.EqualTo(new MainSession(Msk(Monday, 10), Msk(Monday, 18, 50), Msk(Monday, 19))));
        Assert.That(days[1], Is.EqualTo(new TradingDay(new DateOnly(2026, 12, 5), null)));
    }

    [Test]
    public async Task The_calendar_is_kept_for_an_hour_and_read_again_after_it()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Schedule.Add(new FakeScheduleDay(Session(Monday)));
        var time = new FakeTimeProvider(Msk(Monday, 12));
        TradingScheduleClient client = Client(server, time: time);

        await client.Get(MarketExchange.TInvest, CancellationToken.None);
        time.Advance(TimeSpan.FromMinutes(59));
        await client.Get(MarketExchange.TInvest, CancellationToken.None);
        int withinTheHour = server.Data.ScheduleQueries.Count;
        server.Data.Schedule.Add(new FakeScheduleDay(Session(Monday.AddDays(1))));
        time.Advance(TimeSpan.FromMinutes(2));
        TradingCalendar again = await client.Get(MarketExchange.TInvest, CancellationToken.None);

        Assert.That(withinTheHour, Is.EqualTo(1));
        Assert.That(again.Knows(Monday.AddDays(1)), Is.True, "the new day came with the read after the hour");
    }

    [Test]
    public async Task A_failed_read_keeps_the_calendar_before_and_writes_a_warning()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Schedule.Add(new FakeScheduleDay(Session(Monday)));
        var time = new FakeTimeProvider(Msk(Monday, 12));
        var log = new ListLogger();
        TradingScheduleClient client = Client(server, time: time, logger: log);
        await client.Get(MarketExchange.TInvest, CancellationToken.None);

        server.Data.ScheduleFailure = 503;
        time.Advance(TimeSpan.FromHours(2));
        TradingCalendar kept = await client.Get(MarketExchange.TInvest, CancellationToken.None);

        Assert.That(kept.SessionOf(Monday), Is.Not.Null);
        Assert.That(log.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message), Has.Some.Contains("trading schedule"));
    }

    // Second round, finding 6: the minutes of today wait for a calendar that knows today.
    [Test]
    public async Task A_calendar_that_does_not_know_today_is_read_again_a_minute_later()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Schedule.Add(new FakeScheduleDay(Session(Monday.AddDays(-3))));
        var time = new FakeTimeProvider(Msk(Monday, 12));
        TradingScheduleClient client = Client(server, time: time);
        TradingCalendar before = await client.Get(MarketExchange.TInvest, CancellationToken.None);

        server.Data.Schedule.Add(new FakeScheduleDay(Session(Monday)));
        time.Advance(TimeSpan.FromSeconds(59));
        TradingCalendar within = await client.Get(MarketExchange.TInvest, CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(2));
        TradingCalendar after = await client.Get(MarketExchange.TInvest, CancellationToken.None);

        Assert.That((before.Knows(Monday), within.Knows(Monday), after.Knows(Monday)), Is.EqualTo((false, false, true)));
        Assert.That(server.Data.ScheduleQueries, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task A_failed_read_is_tried_again_a_minute_later_and_written_once()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Schedule.Add(new FakeScheduleDay(Session(Monday)));
        var time = new FakeTimeProvider(Msk(Monday, 12));
        var log = new ListLogger();
        TradingScheduleClient client = Client(server, time: time, logger: log);
        await client.Get(MarketExchange.TInvest, CancellationToken.None);
        server.Data.ScheduleFailure = 503;
        time.Advance(TimeSpan.FromHours(1));
        await client.Get(MarketExchange.TInvest, CancellationToken.None);
        time.Advance(TimeSpan.FromMinutes(1));
        await client.Get(MarketExchange.TInvest, CancellationToken.None);

        server.Data.ScheduleFailure = null;
        server.Data.Schedule.Add(new FakeScheduleDay(Session(Monday.AddDays(1))));
        time.Advance(TimeSpan.FromMinutes(1));
        TradingCalendar again = await client.Get(MarketExchange.TInvest, CancellationToken.None);

        Assert.That(again.Knows(Monday.AddDays(1)), Is.True, "read again a minute after the failure, not an hour");
        Assert.That(log.Entries.Count(entry => entry.Level == LogLevel.Warning), Is.EqualTo(1));
    }

    [Test]
    public async Task A_first_read_that_fails_is_an_error()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.ScheduleFailure = 500;

        Assert.ThrowsAsync<HistoryUnavailableException>(async () => await Client(server).Get(MarketExchange.TInvest, CancellationToken.None));
    }

    [Test]
    public async Task Bybit_and_the_shares_off_ask_nothing()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Schedule.Add(new FakeScheduleDay(Session(Monday)));

        TradingCalendar bybit = await Client(server).Get(MarketExchange.Bybit, CancellationToken.None);
        TradingCalendar off = await Client(server, new TInvestSettings()).Get(MarketExchange.TInvest, CancellationToken.None);

        Assert.That(bybit, Is.SameAs(TradingCalendar.Always));
        Assert.That(off.Days, Is.Empty);
        Assert.That(server.Data.ScheduleQueries, Is.Empty);
    }

    private static TradingScheduleClient Client(MarketDataServer server, TInvestSettings? settings = null, FakeTimeProvider? time = null, ILogger? logger = null)
    {
        return new TradingScheduleClient(server.Http, settings ?? On, time ?? new FakeTimeProvider(Msk(Monday, 12)), logger);
    }

    private static (DateOnly From, DateOnly To) Window(string query)
    {
        System.Collections.Specialized.NameValueCollection parameters = System.Web.HttpUtility.ParseQueryString(new Uri($"http://localhost{query}").Query);
        return (DateOnly.Parse(parameters["from"]!, System.Globalization.CultureInfo.InvariantCulture), DateOnly.Parse(parameters["to"]!, System.Globalization.CultureInfo.InvariantCulture));
    }
}
