using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Tests.Shared.Calendars;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

namespace ProfitFox.Tests.Unit.Domain.ValueObjects.MarketData;

/// <summary>
///     Change add-moex-shares, task 2.1: spec trading-calendar — the minutes of the main session, the trading time, the
///     windows of candles from the start of the session, the candle of the end of trading, the day without a schedule and
///     the time of Bybit round the clock; the read back by a number of windows (design.md, decision 11).
/// </summary>
public sealed class TradingCalendarTests
{
    // Monday 2026-11-30 to Sunday 2026-12-13: two weeks of weekdays 10:00–18:55, the auction to 19:00.
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);

    private static readonly TradingCalendar Calendar = MoexDays.Calendar(Monday, Monday.AddDays(14));

    [Test]
    public void Only_the_minute_of_the_main_session_is_in_the_data()
    {
        Assert.That(Calendar.Contains(Msk(Monday, 8, 15)), Is.False, "the morning session");
        Assert.That(Calendar.Contains(Msk(Monday, 12)), Is.True);
        Assert.That(Calendar.Contains(Msk(Monday, 20, 30)), Is.False, "the evening session");
    }

    [Test]
    public void The_minute_of_the_closing_auction_is_in_the_data_and_that_of_the_opening_auction_is_not()
    {
        Assert.That(Calendar.Contains(Msk(Monday, 18, 59)), Is.True);
        Assert.That(Calendar.Contains(Msk(Monday, 19)), Is.False, "the session ends with the auction");
        Assert.That(Calendar.Contains(Msk(Monday, 9, 59)), Is.False);
        Assert.That(Calendar.Contains(Msk(Monday, 10)), Is.True);
    }

    [Test]
    public void A_minute_of_a_Saturday_with_the_weekend_session_is_not_in_the_data()
    {
        // 2026-12-05 is a Saturday: the schedule gives it without a main session.
        Assert.That(Calendar.Contains(Msk(2026, 12, 5, 12)), Is.False);
        Assert.That(Calendar.SessionOf(new DateOnly(2026, 12, 5)), Is.Null);
        Assert.That(Calendar.Knows(new DateOnly(2026, 12, 5)), Is.True);
    }

    [Test]
    public void A_holiday_with_the_main_session_trades_as_a_weekday()
    {
        var holiday = new DateOnly(2026, 11, 4);
        var calendar = new TradingCalendar([Session(holiday)]);

        Assert.That(calendar.Contains(Msk(holiday, 12)), Is.True);
    }

    [Test]
    public void Four_hours_inside_a_day_end_four_hours_later()
    {
        Assert.That(Calendar.Add(Msk(Monday, 11), TimeSpan.FromHours(4)), Is.EqualTo(Msk(Monday, 15)));
    }

    [Test]
    public void The_half_left_at_the_close_runs_on_from_the_next_open()
    {
        Assert.That(Calendar.Add(Msk(Monday, 16, 55), TimeSpan.FromHours(4)), Is.EqualTo(Msk(Monday.AddDays(1), 12)));
    }

    [Test]
    public void The_time_stands_through_the_weekend()
    {
        var friday = new DateOnly(2026, 12, 4);

        Assert.That(Calendar.Add(Msk(friday, 18), TimeSpan.FromHours(4)), Is.EqualTo(Msk(friday.AddDays(3), 13, 5)));
    }

    [Test]
    public void A_duration_that_ends_with_the_trading_ends_then_and_not_at_the_next_open()
    {
        Assert.That(Calendar.Add(Msk(Monday, 14, 55), TimeSpan.FromHours(4)), Is.EqualTo(Msk(Monday, 18, 55)));
    }

    [Test]
    public void A_day_of_duration_is_nearly_three_trading_days()
    {
        Assert.That(Calendar.Add(Msk(Monday, 10), TimeSpan.FromHours(24)), Is.EqualTo(Msk(Monday.AddDays(2), 16, 10)));
    }

    [Test]
    public void A_duration_from_the_evening_or_the_auction_starts_at_the_next_open()
    {
        Assert.That(Calendar.Add(Msk(Monday, 18, 57), TimeSpan.FromHours(1)), Is.EqualTo(Msk(Monday.AddDays(1), 11)));
        Assert.That(Calendar.Add(Msk(Monday.AddDays(1), 7), TimeSpan.FromHours(1)), Is.EqualTo(Msk(Monday.AddDays(1), 11)));
    }

    [Test]
    public void The_elapsed_trading_time_skips_the_night_and_the_auction()
    {
        Assert.That(Calendar.Elapsed(Msk(Monday, 16, 55), Msk(Monday.AddDays(1), 12)), Is.EqualTo(TimeSpan.FromHours(4)));
        Assert.That(Calendar.Elapsed(Msk(Monday, 18, 55), Msk(Monday, 23)), Is.EqualTo(TimeSpan.Zero));
    }

    [Test]
    public void A_duration_through_a_day_the_schedule_does_not_know_has_no_end()
    {
        var friday = new DateOnly(2026, 12, 4);
        var calendar = new TradingCalendar(Weekdays(Monday, friday.AddDays(1)));

        Assert.That(calendar.Add(Msk(friday, 18), TimeSpan.FromHours(4)), Is.Null, "the schedule of Monday has not come");
        Assert.That(calendar.Add(Msk(friday, 12), TimeSpan.FromHours(4)), Is.EqualTo(Msk(friday, 16)), "inside the known Friday");
    }

    [Test]
    public void A_minute_of_a_day_the_schedule_does_not_know_is_not_in_the_data()
    {
        var calendar = new TradingCalendar([Session(Monday)]);

        Assert.That(calendar.Contains(Msk(Monday.AddDays(1), 12)), Is.False);
        Assert.That(calendar.Knows(Monday.AddDays(1)), Is.False);
    }

    [Test]
    public void The_windows_of_4h_run_from_the_open_and_the_last_ends_with_the_auction()
    {
        Assert.That(Calendar.Windows(Monday, TimeSpan.FromHours(4)), Is.EqualTo(new[]
        {
            new TimeRange(Msk(Monday, 10), Msk(Monday, 14)),
            new TimeRange(Msk(Monday, 14), Msk(Monday, 18)),
            new TimeRange(Msk(Monday, 18), Msk(Monday, 19))
        }));
    }

    [Test]
    public void A_day_has_nine_windows_of_1h()
    {
        IReadOnlyList<TimeRange> windows = Calendar.Windows(Monday, TimeSpan.FromHours(1));

        Assert.That(windows, Has.Count.EqualTo(9));
        Assert.That(windows[0].From, Is.EqualTo(Msk(Monday, 10)));
        Assert.That(windows[^1].Until, Is.EqualTo(Msk(Monday, 19)));
    }

    [Test]
    public void The_former_hours_cut_the_tail_of_4h_at_18_50()
    {
        var day = new DateOnly(2026, 3, 20);
        var calendar = new TradingCalendar([Session(day, "10:00", "18:40", "18:50"), Session(day.AddDays(3))]);

        Assert.That(calendar.Windows(day, TimeSpan.FromHours(4)), Is.EqualTo(new[]
        {
            new TimeRange(Msk(day, 10), Msk(day, 14)),
            new TimeRange(Msk(day, 14), Msk(day, 18)),
            new TimeRange(Msk(day, 18), Msk(day, 18, 50))
        }));
        Assert.That(calendar.Windows(day.AddDays(3), TimeSpan.FromHours(4))[^1].Until, Is.EqualTo(Msk(day.AddDays(3), 19)), "the next days as the schedule gives");
    }

    [Test]
    public void The_candle_of_1d_is_the_whole_session()
    {
        Assert.That(Calendar.Windows(Monday, TimeSpan.FromDays(1)), Is.EqualTo(new[] { new TimeRange(Msk(Monday, 10), Msk(Monday, 19)) }));
    }

    [Test]
    public void A_day_without_a_session_has_no_windows()
    {
        Assert.That(Calendar.Windows(new DateOnly(2026, 12, 5), TimeSpan.FromHours(1)), Is.Empty);
    }

    [Test]
    public void The_window_of_a_moment_is_that_of_its_session()
    {
        Assert.That(Calendar.WindowOf(Msk(Monday, 15, 30), TimeSpan.FromHours(4)), Is.EqualTo(new TimeRange(Msk(Monday, 14), Msk(Monday, 18))));
        Assert.That(Calendar.WindowOf(Msk(Monday, 18, 59), TimeSpan.FromHours(4)), Is.EqualTo(new TimeRange(Msk(Monday, 18), Msk(Monday, 19))));
        Assert.That(Calendar.WindowOf(Msk(Monday, 20, 30), TimeSpan.FromHours(4)), Is.Null);
    }

    [Test]
    public void The_tail_of_4h_and_the_last_5m_before_the_auction_end_the_trading()
    {
        Assert.That(Calendar.EndsTrading(Msk(Monday, 19)), Is.True, "4h 18:00–19:00");
        Assert.That(Calendar.EndsTrading(Msk(Monday, 18, 55)), Is.True, "5m 18:50–18:55");
        Assert.That(Calendar.EndsTrading(Msk(Monday, 18)), Is.False, "4h 14:00–18:00");
        Assert.That(Calendar.EndsTrading(Msk(Monday, 18, 50)), Is.False);
    }

    [Test]
    public void Five_hundred_windows_of_4h_start_167_trading_days_back()
    {
        TradingCalendar calendar = MoexDays.Calendar(new DateOnly(2024, 11, 1), Monday.AddDays(1));
        DateTimeOffset moment = Msk(Monday, 20);

        DateTimeOffset start = calendar.Back(moment, TimeSpan.FromHours(4), 500);

        DateOnly[] trading = [.. calendar.Days.Where(day => day.Session is not null).Select(day => day.Date).Where(day => day <= Monday)];
        Assert.That(TradingCalendar.DayOf(start), Is.EqualTo(trading[^167]), "500 = 3 × 166 + 2: two windows of the 167th day");
        Assert.That(start, Is.EqualTo(Msk(trading[^167], 14)));
        Assert.That(calendar.Windows(start, moment, TimeSpan.FromHours(4)), Has.Count.EqualTo(500));
        DateTimeOffset boundary = Msk(Monday, 19);
        Assert.That(TradingCalendar.Always.Back(boundary, TimeSpan.FromHours(4), 500), Is.EqualTo(boundary - (TimeSpan.FromHours(4) * 500)), "Bybit subtracts the wall time");
        Assert.That(TradingCalendar.Always.Back(moment, TimeSpan.FromHours(4), 500), Is.EqualTo(boundary - (TimeSpan.FromHours(4) * 500)), "from the boundary of UTC not later than the moment");
    }

    [Test]
    public void The_back_of_a_moment_inside_a_window_counts_only_closed_windows()
    {
        // 15:30: the window 14–18 is open, the last closed one is 10–14.
        Assert.That(Calendar.Back(Msk(Monday.AddDays(1), 15, 30), TimeSpan.FromHours(4), 1), Is.EqualTo(Msk(Monday.AddDays(1), 10)));
        Assert.That(Calendar.Back(Msk(Monday.AddDays(1), 15, 30), TimeSpan.FromHours(4), 2), Is.EqualTo(Msk(Monday, 18)));
    }

    [Test]
    public void A_calendar_shorter_than_the_count_gives_its_start()
    {
        Assert.That(Calendar.Back(Msk(Monday.AddDays(1), 12), TimeSpan.FromHours(4), 100), Is.EqualTo(TradingCalendar.MidnightOf(Monday)));
    }

    [Test]
    public void The_minute_before_the_open_is_the_last_minute_of_the_session_before()
    {
        DateTimeOffset start = Calendar.Back(Msk(Monday.AddDays(1), 10), TimeSpan.FromMinutes(1), 1);

        Assert.That(start, Is.EqualTo(Msk(Monday, 18, 59)));
    }

    [Test]
    public void The_next_open_after_the_evening_is_the_next_morning()
    {
        Assert.That(Calendar.NextOpen(Msk(Monday, 20, 30)), Is.EqualTo(Msk(Monday.AddDays(1), 10)));
        Assert.That(Calendar.NextOpen(Msk(new DateOnly(2026, 12, 4), 20)), Is.EqualTo(Msk(new DateOnly(2026, 12, 7), 10)), "Friday evening opens on Monday");
    }

    [Test]
    public void The_next_open_is_unknown_when_the_schedule_does_not_know_the_next_day()
    {
        var calendar = new TradingCalendar([Session(Monday)]);

        Assert.That(calendar.NextOpen(Msk(Monday, 20)), Is.Null);
    }

    // Third round of add-moex-shares, finding N5: the session whose close a restart reads from history.
    [Test]
    public void The_last_session_ended_by_a_moment_is_that_of_the_trading_day_before()
    {
        var friday = new DateOnly(2026, 12, 4);
        MainSession fridays = Calendar.SessionOf(friday)!;

        Assert.That(Calendar.LastSessionBy(Msk(friday.AddDays(2), 13)), Is.EqualTo(fridays), "on Sunday");
        Assert.That(Calendar.LastSessionBy(Msk(friday.AddDays(3), 12)), Is.EqualTo(fridays), "on Monday in the session: the session of Monday has not ended");
        Assert.That(Calendar.LastSessionBy(Msk(friday.AddDays(3), 19)), Is.EqualTo(Calendar.SessionOf(friday.AddDays(3))), "once the auction of Monday ended");
        Assert.That(Calendar.LastSessionBy(Msk(Monday, 9)), Is.Null, "the calendar has no session before its first");
        Assert.That(TradingCalendar.Always.LastSessionBy(Msk(Monday, 12)), Is.Null);
    }

    [Test]
    public void Bybit_counts_the_wall_time_round_the_clock()
    {
        TradingCalendar always = TradingCalendar.Always;
        var saturday = new DateTimeOffset(2026, 12, 5, 22, 0, 0, TimeSpan.Zero);

        Assert.That(always.Add(saturday, TimeSpan.FromHours(4)), Is.EqualTo(saturday.AddHours(4)));
        Assert.That(always.Contains(saturday), Is.True);
        Assert.That(always.Knows(new DateOnly(1999, 1, 1)), Is.True);
        Assert.That(always.EndsTrading(saturday), Is.False);
        Assert.That(always.WindowOf(saturday.AddMinutes(30), TimeSpan.FromHours(4)), Is.EqualTo(new TimeRange(saturday.AddHours(-2), saturday.AddHours(2))), "the window of UTC");
        Assert.That(always.Elapsed(saturday, saturday.AddHours(9)), Is.EqualTo(TimeSpan.FromHours(9)));
        Assert.That(always.NextOpen(saturday), Is.Null);
    }
}
