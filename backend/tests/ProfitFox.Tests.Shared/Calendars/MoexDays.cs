using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Tests.Shared.Calendars;

/// <summary>
///     Schedules of the main session of shares for tests (change add-moex-shares): days of Moscow with the continuous trading
///     and the closing auction given in Moscow time.
/// </summary>
public static class MoexDays
{
    /// <summary>
    ///     A moment of Moscow time.
    /// </summary>
    public static DateTimeOffset Msk(int year, int month, int day, int hour, int minute = 0)
    {
        return new DateTimeOffset(year, month, day, hour, minute, 0, TradingCalendar.Moscow).ToUniversalTime();
    }

    public static DateTimeOffset Msk(DateOnly day, int hour, int minute = 0)
    {
        return Msk(day.Year, day.Month, day.Day, hour, minute);
    }

    /// <summary>
    ///     A day with the main session from <paramref name="start" /> to <paramref name="end" /> and the closing auction
    ///     until <paramref name="auctionEnd" />, times of Moscow as <c>hh:mm</c>.
    /// </summary>
    public static TradingDay Session(DateOnly day, string start = "10:00", string end = "18:55", string auctionEnd = "19:00")
    {
        return new TradingDay(day, new MainSession(At(day, start), At(day, end), At(day, auctionEnd)));
    }

    public static TradingDay Closed(DateOnly day)
    {
        return new TradingDay(day, null);
    }

    /// <summary>
    ///     The days from <paramref name="from" /> to <paramref name="until" />, the end not included: weekdays trade
    ///     <c>10:00–18:55</c> with the auction to <c>19:00</c>, Saturdays and Sundays do not.
    /// </summary>
    public static IReadOnlyList<TradingDay> Weekdays(DateOnly from, DateOnly until, string start = "10:00", string end = "18:55", string auctionEnd = "19:00")
    {
        List<TradingDay> days = [];
        for (DateOnly day = from; day < until; day = day.AddDays(1))
        {
            days.Add(day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? Closed(day) : Session(day, start, end, auctionEnd));
        }

        return days;
    }

    public static TradingCalendar Calendar(DateOnly from, DateOnly until)
    {
        return new TradingCalendar(Weekdays(from, until));
    }

    private static DateTimeOffset At(DateOnly day, string time)
    {
        var clock = TimeOnly.ParseExact(time, "HH:mm");
        return Msk(day, clock.Hour, clock.Minute);
    }
}
