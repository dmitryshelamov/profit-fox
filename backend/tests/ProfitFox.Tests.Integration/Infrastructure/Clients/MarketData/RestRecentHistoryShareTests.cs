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
