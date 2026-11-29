using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Infrastructure.Clients.MarketData;
using ProfitFox.Tests.Integration.MarketData;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.MarketData;

/// <summary>
///     Change add-moex-shares, task 4.3: spec market-history «Число свечей акции» over the REST of the fake market-data
///     service with two years of history of a share — the last N candles of a share are N windows of the main session counted
///     back by the calendar, not N lengths of the timeframe of wall time.
/// </summary>
public sealed class RestRecentHistoryShareTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);

    private static readonly DateOnly TwoYearsBefore = new DateOnly(2024, 11, 25);

    private static readonly TimeSpan FourHours = TimeSpan.FromHours(4);

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private static readonly TradingCalendar Calendar = Calendar(TwoYearsBefore, Monday.AddDays(7));

    [Test]
    public async Task Five_hundred_candles_of_4h_are_five_hundred_and_start_167_trading_days_back()
    {
        await using MarketDataServer server = await Server(Msk(Monday, 20));
        var history = new RestRecentHistory(server.Http);

        RecentRead<HistoryCandle> read = await history.ShareCandles("sber", Calendar, FourHours, Msk(Monday, 20), 500, CancellationToken.None);

        Assert.That(read.Loading, Is.False);
        Assert.That(read.Items, Has.Count.EqualTo(500), "not about 180");
        Assert.That(read.Missing, Is.Zero);
        Assert.That(TradingCalendar.DayOf(read.Items[0].OpenTime), Is.EqualTo(TradingDaysTo(Monday)[^167]));
        Assert.That(read.Items[^1].OpenTime, Is.EqualTo(Msk(Monday, 18)));
        Assert.That(read.Items[^1].CloseTime, Is.EqualTo(Msk(Monday, 19)));
    }

    // Second round, finding 9: the windows without trades of a quiet share are covered and missing nothing.
    [Test]
    public async Task A_quiet_share_has_fewer_than_500_candles_of_1h_and_misses_nothing()
    {
        await using MarketDataServer server = await Server(Msk(Monday, 20));
        server.Data.QuietAt = (id, open) => id == "sber" && open.Hour % 2 == 0;

        RecentRead<HistoryCandle> read = await new RestRecentHistory(server.Http).ShareCandles("sber", Calendar, Hour, Msk(Monday, 20), 500, CancellationToken.None);

        Assert.That(read.Items, Has.Count.LessThan(300), "the hours opened at an even hour of UTC have no candle");
        Assert.That(read.Missing, Is.Zero, "there is history before the page");
    }

    [Test]
    public async Task A_quiet_share_at_the_start_of_its_history_misses_the_windows_before_it()
    {
        await using MarketDataServer server = await Server(Msk(Monday, 20));
        server.Data.QuietAt = (id, open) => id == "sber" && open.Hour % 2 == 0;
        IReadOnlyList<DateOnly> trading = TradingDaysTo(Monday);
        server.Data.CoveredFroms["sber"] = Msk(trading[^10], 0);

        RecentRead<HistoryCandle> read = await new RestRecentHistory(server.Http).ShareCandles("sber", Calendar, Hour, Msk(Monday, 20), 500, CancellationToken.None);

        Assert.That(read.Missing, Is.EqualTo(500 - (10 * 9)), "nine windows of 1h a day in the ten days covered");
    }

    // Third round, finding N1: only the earliest windows of the page left uncovered end the history. A window at the fresh
    // edge the service has not covered yet gives no candle now and misses nothing.
    [Test]
    public async Task A_window_at_the_fresh_edge_the_service_has_not_covered_yet_gives_no_candle_and_misses_nothing()
    {
        DateTimeOffset now = Msk(Monday, 14).AddSeconds(30);
        await using MarketDataServer server = await Server(now);
        server.Data.CoveredLags["sber"] = TimeSpan.FromMinutes(1);

        RecentRead<HistoryCandle> lagging = await new RestRecentHistory(server.Http).ShareCandles("sber", Calendar, FourHours, now, 500, CancellationToken.None);
        server.Data.CoveredLags.Clear();
        RecentRead<HistoryCandle> covered = await new RestRecentHistory(server.Http).ShareCandles("sber", Calendar, FourHours, now, 500, CancellationToken.None);

        Assert.That(lagging.Items, Has.Count.EqualTo(499), "the hour 13:00–14:00 is not covered yet, so the window 10:00–14:00 has no candle");
        Assert.That(lagging.Items[^1].OpenTime, Is.EqualTo(Msk(Monday.AddDays(-3), 18)), "Friday 18:00");
        Assert.That(lagging.Missing, Is.Zero, "the history before the page is there");
        Assert.That(covered.Items[^1].OpenTime, Is.EqualTo(Msk(Monday, 10)), "the candle appears on the next read");
        Assert.That(covered.Missing, Is.Zero);
    }

    [Test]
    public async Task A_hole_in_the_middle_of_the_history_is_a_gap_and_misses_nothing()
    {
        await using MarketDataServer server = await Server(Msk(Monday, 20));
        DateOnly holed = TradingDaysTo(Monday)[^20];
        server.Data.Holes["sber"] = [(Msk(holed, 0), Msk(holed.AddDays(1), 0))];

        RecentRead<HistoryCandle> read = await new RestRecentHistory(server.Http).ShareCandles("sber", Calendar, FourHours, Msk(Monday, 20), 500, CancellationToken.None);

        Assert.That(read.Items, Has.Count.EqualTo(497), "the three windows of the day of the hole have no candle");
        Assert.That(read.Items.Select(candle => TradingCalendar.DayOf(candle.OpenTime)), Has.None.EqualTo(holed));
        Assert.That(TradingCalendar.DayOf(read.Items[0].OpenTime), Is.EqualTo(TradingDaysTo(Monday)[^167]), "the page starts where it did");
        Assert.That(read.Missing, Is.Zero, "everything before the hole is still reached");
    }

    [Test]
    public async Task Only_the_earliest_uncovered_windows_are_missing_with_a_hole_and_a_lagging_edge_after_them()
    {
        DateTimeOffset now = Msk(Monday, 14).AddSeconds(30);
        await using MarketDataServer server = await Server(now);
        DateOnly[] trading = TradingDaysTo(Monday);
        server.Data.CoveredFroms["sber"] = Msk(trading[^100], 0);
        server.Data.Holes["sber"] = [(Msk(trading[^20], 0), Msk(trading[^20].AddDays(1), 0))];
        server.Data.CoveredLags["sber"] = TimeSpan.FromMinutes(1);

        RecentRead<HistoryCandle> read = await new RestRecentHistory(server.Http).ShareCandles("sber", Calendar, FourHours, now, 500, CancellationToken.None);

        // 99 whole days and the window 10:00–14:00 of Monday are counted back: 298 windows, of them the hole takes three and
        // the lagging edge one.
        Assert.That(read.Items, Has.Count.EqualTo((99 * 3) - 3));
        Assert.That(read.Missing, Is.EqualTo(500 - ((99 * 3) + 1)), "the windows before the start of the history only");
    }

    // Fourth round, finding N6: the earliest windows of a page left uncovered end the history only when the page before them
    // has no coverage either; a hole that crosses the early edge of a page is a gap, and the candles before it are given.
    // The first page of 4h before Monday 20:00 starts at 14:00 of the 167th trading day back, the second one at 18:00 of the
    // 334th.
    [Test]
    public async Task A_hole_across_the_early_edge_of_the_second_page_is_a_gap_and_the_paging_goes_on()
    {
        await using MarketDataServer server = await Server(Msk(Monday, 20));
        DateOnly[] trading = TradingDaysTo(Monday);
        server.Data.Holes["sber"] = [(Msk(trading[^337], 0), Msk(trading[^332], 0))];
        var history = new RestRecentHistory(server.Http);
        RecentRead<HistoryCandle> first = await history.ShareCandles("sber", Calendar, FourHours, Msk(Monday, 20), 500, CancellationToken.None);

        RecentRead<HistoryCandle> second = await history.ShareCandles("sber", Calendar, FourHours, first.Items[0].OpenTime, 500, CancellationToken.None);

        Assert.That(first.Items[0].OpenTime, Is.EqualTo(Msk(trading[^167], 14)));
        Assert.That(second.Missing, Is.Zero, "there is history before the hole");
        Assert.That(second.Items, Has.Count.EqualTo(500), "the candles before the hole fill the page");
        Assert.That(second.Items.Select(candle => TradingCalendar.DayOf(candle.OpenTime)), Has.None.InRange(trading[^337], trading[^333]));
        Assert.That(TradingCalendar.DayOf(second.Items[0].OpenTime), Is.LessThan(trading[^337]));
    }

    [Test]
    public async Task A_page_inside_a_hole_gives_the_candles_before_the_hole_and_the_paging_goes_on()
    {
        await using MarketDataServer server = await Server(Msk(Monday, 20));
        DateOnly[] trading = TradingDaysTo(Monday);
        server.Data.Holes["sber"] = [(Msk(trading[^340], 0), Msk(trading[^166], 0))];

        RecentRead<HistoryCandle> read = await new RestRecentHistory(server.Http).ShareCandles("sber", Calendar, FourHours, Msk(trading[^167], 14), 500, CancellationToken.None);

        Assert.That(read.Missing, Is.Zero);
        Assert.That(read.Items, Is.Not.Empty, "the next page starts before the hole, not at the same moment again");
        Assert.That(TradingCalendar.DayOf(read.Items[^1].OpenTime), Is.EqualTo(trading[^341]));
    }

    [Test]
    public async Task The_real_start_of_the_history_on_the_second_page_ends_the_paging()
    {
        await using MarketDataServer server = await Server(Msk(Monday, 20));
        DateOnly[] trading = TradingDaysTo(Monday);
        server.Data.CoveredFroms["sber"] = Msk(trading[^300], 0);

        RecentRead<HistoryCandle> read = await new RestRecentHistory(server.Http).ShareCandles("sber", Calendar, FourHours, Msk(trading[^167], 14), 500, CancellationToken.None);

        Assert.That(TradingCalendar.DayOf(read.Items[0].OpenTime), Is.EqualTo(trading[^300]));
        Assert.That(read.Missing, Is.EqualTo(500 - read.Items.Count).And.GreaterThan(0), "nothing is covered before the start either");
    }

    [Test]
    public async Task A_page_the_history_does_not_cover_at_all_misses_every_window()
    {
        await using MarketDataServer server = await Server(Msk(Monday, 20));
        DateOnly[] trading = TradingDaysTo(Monday);
        server.Data.CoveredFroms["sber"] = Msk(trading[^10], 0);

        RecentRead<HistoryCandle> read = await new RestRecentHistory(server.Http).ShareCandles("sber", Calendar, FourHours, Msk(trading[^10], 0), 500, CancellationToken.None);

        Assert.That(read.Items, Is.Empty);
        Assert.That(read.Missing, Is.EqualTo(500));
    }

    [Test]
    public async Task A_page_the_calendar_ends_in_misses_the_windows_before_the_calendar()
    {
        await using MarketDataServer server = await Server(Msk(Monday, 20));
        DateOnly third = TradingDaysTo(Monday)[2];

        RecentRead<HistoryCandle> read = await new RestRecentHistory(server.Http).ShareCandles("sber", Calendar, FourHours, Msk(third, 20), 500, CancellationToken.None);

        Assert.That(read.Items, Has.Count.EqualTo(9), "three days of three windows are all the calendar has");
        Assert.That(read.Missing, Is.EqualTo(491));
    }

    [Test]
    public void The_former_subtraction_of_wall_time_would_give_about_180_candles_of_4h()
    {
        DateTimeOffset before = Msk(Monday, 20);
        var to = new DateTimeOffset(before.UtcTicks - (before.UtcTicks % FourHours.Ticks), TimeSpan.Zero);

        int windows = Calendar.Windows(to - (FourHours * 500), before, FourHours).Count;

        Assert.That(windows, Is.InRange(170, 190), "the window of to − interval × limit holds only the sessions of 83 days");
    }

    [Test]
    public async Task Five_hundred_candles_of_1h_are_five_hundred_and_start_56_trading_days_back()
    {
        await using MarketDataServer server = await Server(Msk(Monday, 20));

        RecentRead<HistoryCandle> read = await new RestRecentHistory(server.Http).ShareCandles("sber", Calendar, Hour, Msk(Monday, 20), 500, CancellationToken.None);

        Assert.That(read.Items, Has.Count.EqualTo(500));
        Assert.That(TradingCalendar.DayOf(read.Items[0].OpenTime), Is.EqualTo(TradingDaysTo(Monday)[^56]), "500 = 9 × 55 + 5");
    }

    [Test]
    public async Task A_shorter_history_gives_what_it_holds_and_tells_what_is_missing()
    {
        await using MarketDataServer server = await Server(Msk(Monday, 20));
        DateOnly[] trading = TradingDaysTo(Monday);
        server.Data.CoveredFroms["sber"] = Msk(trading[^250], 0);

        RecentRead<HistoryCandle> read = await new RestRecentHistory(server.Http).ShareCandles("sber", Calendar, FourHours, Msk(Monday, 20), 1200, CancellationToken.None);

        Assert.That(read.Items, Has.Count.EqualTo(750));
        Assert.That(read.Missing, Is.EqualTo(450));
    }

    [Test]
    public async Task At_15_30_the_last_candle_of_4h_is_the_one_closed_at_14_00()
    {
        await using MarketDataServer server = await Server(Msk(Monday, 15, 30));

        RecentRead<HistoryCandle> read = await new RestRecentHistory(server.Http).ShareCandles("sber", Calendar, FourHours, Msk(Monday, 15, 30), 10, CancellationToken.None);

        Assert.That(read.Items[^1].OpenTime, Is.EqualTo(Msk(Monday, 10)), "the current day is included");
        Assert.That(read.Items[^1].CloseTime, Is.EqualTo(Msk(Monday, 14)));
        Assert.That(read.Items, Has.Count.EqualTo(10));
    }

    [Test]
    public async Task No_candle_of_the_evening_or_the_morning_is_given()
    {
        await using MarketDataServer server = await Server(Msk(Monday, 20));

        RecentRead<HistoryCandle> read = await new RestRecentHistory(server.Http).ShareCandles("sber", Calendar, Hour, Msk(Monday, 20), 300, CancellationToken.None);

        Assert.That(read.Items.All(candle => Calendar.Contains(candle.OpenTime)), Is.True);
        Assert.That(read.Items.Select(candle => candle.OpenTime), Has.None.EqualTo(Msk(Monday, 19)));
    }

    [Test]
    public async Task The_minute_before_the_open_is_the_last_minute_of_the_session_before()
    {
        await using MarketDataServer server = await Server(Msk(Monday, 10, 0));

        RecentRead<HistoryCandle> read = await new RestRecentHistory(server.Http).ShareCandles("sber", Calendar, TimeSpan.FromMinutes(1), Msk(Monday, 10), 1, CancellationToken.None);

        Assert.That(read.Items.Single().OpenTime, Is.EqualTo(Msk(Monday.AddDays(-3), 18, 59)), "Friday 18:59, not 09:59");
    }

    // Third round, finding N5: the close of the session before, as the scanner reads it after a restart at the weekend — the
    // day candle of Friday from one request of its hourly candles.
    [Test]
    public async Task The_day_candle_of_the_session_before_is_one_request_of_its_hours()
    {
        DateOnly friday = Monday.AddDays(-3);
        await using MarketDataServer server = await Server(Msk(Monday.AddDays(-1), 13));
        server.Data.Closes["sber"] = "300";

        RecentRead<HistoryCandle> read = await new RestRecentHistory(server.Http).ShareCandles("sber", Calendar, TimeSpan.FromDays(1), Calendar.LastSessionBy(Msk(Monday.AddDays(-1), 13))!.ClosingAuctionEnd, 1, CancellationToken.None);

        Assert.That(read.Items.Select(candle => (candle.OpenTime, candle.CloseTime, candle.Close)), Is.EqualTo(new[] { (Msk(friday, 10), (DateTimeOffset?)Msk(friday, 19), "300") }));
        Assert.That(server.Data.RestRequests, Is.EqualTo(new[] { "candles sber 1h" }), "one bounded read");
        Assert.That(server.Data.RestQueries.Single(), Does.Contain(Uri.EscapeDataString(Msk(friday, 10).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture))).Or.Contain(Msk(friday, 10).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)), "the hours of Friday alone");
    }

    [Test]
    public async Task A_share_the_service_still_loads_is_loading()
    {
        await using MarketDataServer server = await Server(Msk(Monday, 20));
        server.Data.Loading.Add("sber");

        RecentRead<HistoryCandle> read = await new RestRecentHistory(server.Http).ShareCandles("sber", Calendar, Hour, Msk(Monday, 20), 500, CancellationToken.None);

        Assert.That(read.Loading, Is.True);
    }

    private static DateOnly[] TradingDaysTo(DateOnly last)
    {
        return [.. Calendar.Days.Where(day => day.Session is not null && day.Date <= last).Select(day => day.Date)];
    }

    private static async Task<MarketDataServer> Server(DateTimeOffset now)
    {
        MarketDataServer server = await MarketDataServer.Start();
        server.Data.Time = new FakeTimeProvider(now);
        server.Data.CoveredFroms["sber"] = Msk(TwoYearsBefore, 0);
        return server;
    }
}
