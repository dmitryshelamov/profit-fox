namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     The trading time of an exchange (change add-moex-shares, design.md, decisions 3 and 11; spec trading-calendar): the
///     days its schedule knows, each with its main session or without one. A minute is in the data when it opens in the
///     main session; a duration counts only the continuous trading and stands while the session is closed; the windows of
///     candles run from the start of the session. A day the schedule does not know has no minutes, and a duration that
///     goes through it has no end. <see cref="Always" /> is the time of Bybit: round the clock, the windows of UTC, and a
///     duration ends as many wall hours later as it lasts.
///     <para>
///         Days are dated in Moscow, a constant <c>UTC+3</c>; the bounds of their sessions are moments of UTC as the
///         schedule gives them.
///     </para>
/// </summary>
public sealed class TradingCalendar
{
    /// <summary>
    ///     The offset of Moscow from UTC: the date of a day and a midnight of the fee of a night are counted in it.
    /// </summary>
    public static readonly TimeSpan Moscow = TimeSpan.FromHours(3);

    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    private readonly SortedDictionary<DateOnly, TradingDay> _days;

    /// <summary>
    ///     The trading time round the clock (spec trading-calendar «Круглосуточное время Bybit»).
    /// </summary>
    public static TradingCalendar Always { get; } = new TradingCalendar([], always: true);

    /// <summary>
    ///     Whether the time is round the clock: every minute trades, every duration is wall time.
    /// </summary>
    public bool AlwaysOpen { get; }

    /// <summary>
    ///     The days the schedule knows, from the earliest; none for <see cref="Always" />.
    /// </summary>
    public IReadOnlyList<TradingDay> Days { get; }

    public DateOnly? FirstDay => Days.Count > 0 ? Days[0].Date : null;

    public DateOnly? LastDay => Days.Count > 0 ? Days[^1].Date : null;

    /// <summary>
    ///     A calendar of the days of a schedule; a day given twice keeps its last entry.
    /// </summary>
    public TradingCalendar(IEnumerable<TradingDay> days)
        : this(days, always: false)
    {
    }

    private TradingCalendar(IEnumerable<TradingDay> days, bool always)
    {
        AlwaysOpen = always;
        _days = [];
        foreach (TradingDay day in days)
        {
            _days[day.Date] = day;
        }

        Days = [.. _days.Values];
    }

    /// <summary>
    ///     The date in Moscow of <paramref name="moment" />.
    /// </summary>
    public static DateOnly DayOf(DateTimeOffset moment)
    {
        return DateOnly.FromDateTime(moment.UtcDateTime + Moscow);
    }

    /// <summary>
    ///     The midnight in Moscow that starts <paramref name="day" />, as a moment of UTC.
    /// </summary>
    public static DateTimeOffset MidnightOf(DateOnly day)
    {
        return new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), Moscow).ToUniversalTime();
    }

    /// <summary>
    ///     Whether the schedule tells <paramref name="day" />, with a main session or without one. <see cref="Always" />
    ///     knows every day.
    /// </summary>
    public bool Knows(DateOnly day)
    {
        return AlwaysOpen || _days.ContainsKey(day);
    }

    /// <summary>
    ///     The main session of <paramref name="day" />; null for a day without one and for a day the schedule does not know.
    /// </summary>
    public MainSession? SessionOf(DateOnly day)
    {
        return _days.TryGetValue(day, out TradingDay? known) ? known.Session : null;
    }

    /// <summary>
    ///     Whether <paramref name="moment" /> is in the main session of its day: not before the start of the continuous
    ///     trading and before the end of the closing auction (spec trading-calendar «Минуты основной сессии»). A minute is in
    ///     the data when its open is.
    /// </summary>
    public bool Contains(DateTimeOffset moment)
    {
        if (AlwaysOpen)
        {
            return true;
        }

        return SessionOf(DayOf(moment)) is { } session && session.Start <= moment && moment < session.ClosingAuctionEnd;
    }

    /// <summary>
    ///     The moment by which <paramref name="duration" /> of continuous trading has passed after
    ///     <paramref name="moment" /> (spec trading-calendar «Торговое время»): the time stands while the session is closed. A
    ///     duration that ends with the end of the trading of a day ends then, not at the next open. Null when a day on the way
    ///     is not in the schedule. <see cref="Always" /> adds the wall time.
    /// </summary>
    public DateTimeOffset? Add(DateTimeOffset moment, TimeSpan duration)
    {
        if (AlwaysOpen)
        {
            return moment + duration;
        }

        if (duration <= TimeSpan.Zero)
        {
            return moment;
        }

        TimeSpan left = duration;
        for (DateOnly day = DayOf(moment); ; day = day.AddDays(1))
        {
            if (!_days.TryGetValue(day, out TradingDay? known))
            {
                return null;
            }

            if (known.Session is not { } session)
            {
                continue;
            }

            DateTimeOffset from = moment > session.Start ? moment : session.Start;
            if (from >= session.End)
            {
                continue;
            }

            TimeSpan available = session.End - from;
            if (left <= available)
            {
                return from + left;
            }

            left -= available;
        }
    }

    /// <summary>
    ///     How much continuous trading lies in [<paramref name="from" />, <paramref name="to" />); a day the schedule does
    ///     not know adds none. <see cref="Always" /> gives the wall time.
    /// </summary>
    public TimeSpan Elapsed(DateTimeOffset from, DateTimeOffset to)
    {
        if (to <= from)
        {
            return TimeSpan.Zero;
        }

        if (AlwaysOpen)
        {
            return to - from;
        }

        TimeSpan elapsed = TimeSpan.Zero;
        for (DateOnly day = DayOf(from); day <= DayOf(to); day = day.AddDays(1))
        {
            if (SessionOf(day) is not { } session)
            {
                continue;
            }

            DateTimeOffset start = from > session.Start ? from : session.Start;
            DateTimeOffset end = to < session.End ? to : session.End;
            if (end > start)
            {
                elapsed += end - start;
            }
        }

        return elapsed;
    }

    /// <summary>
    ///     The windows of the candles of <paramref name="timeframe" /> of <paramref name="day" />, in order (spec
    ///     trading-calendar «Окно свечи от начала сессии»): from the start of the continuous trading one after another, the
    ///     last cut at the end of the closing auction; a day of <c>1d</c> is one window over the whole session. None for a day
    ///     without a session or one the schedule does not know. <see cref="Always" /> gives the windows of UTC of the UTC
    ///     day.
    /// </summary>
    public IReadOnlyList<TimeRange> Windows(DateOnly day, TimeSpan timeframe)
    {
        if (timeframe <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeframe), timeframe, "A timeframe is longer than zero.");
        }

        DateTimeOffset start;
        DateTimeOffset end;
        if (AlwaysOpen)
        {
            start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            end = start + Day;
        }
        else if (SessionOf(day) is { } session)
        {
            start = session.Start;
            end = session.ClosingAuctionEnd;
        }
        else
        {
            return [];
        }

        if (timeframe >= Day)
        {
            return [new TimeRange(start, AlwaysOpen ? start + timeframe : end)];
        }

        List<TimeRange> windows = [];
        for (DateTimeOffset open = start; open < end; open += timeframe)
        {
            DateTimeOffset close = open + timeframe;
            windows.Add(new TimeRange(open, close < end || AlwaysOpen ? close : end));
        }

        return windows;
    }

    /// <summary>
    ///     The windows of <paramref name="timeframe" /> that lie whole in [<paramref name="from" />, <paramref name="to" />),
    ///     in order.
    /// </summary>
    public IReadOnlyList<TimeRange> Windows(DateTimeOffset from, DateTimeOffset to, TimeSpan timeframe)
    {
        List<TimeRange> windows = [];
        if (to <= from)
        {
            return windows;
        }

        if (AlwaysOpen)
        {
            for (DateTimeOffset open = Ceiling(from, timeframe); open + timeframe <= to; open += timeframe)
            {
                windows.Add(new TimeRange(open, open + timeframe));
            }

            return windows;
        }

        for (DateOnly day = DayOf(from); day <= DayOf(to); day = day.AddDays(1))
        {
            windows.AddRange(Windows(day, timeframe).Where(window => window.From >= from && window.Until <= to));
        }

        return windows;
    }

    /// <summary>
    ///     The window of <paramref name="timeframe" /> that holds <paramref name="moment" />; null outside the main session.
    ///     <see cref="Always" /> gives the window of UTC.
    /// </summary>
    public TimeRange? WindowOf(DateTimeOffset moment, TimeSpan timeframe)
    {
        if (AlwaysOpen)
        {
            DateTimeOffset open = Floor(moment, timeframe);
            return new TimeRange(open, open + timeframe);
        }

        foreach (TimeRange window in Windows(DayOf(moment), timeframe))
        {
            if (window.From <= moment && moment < window.Until)
            {
                return window;
            }
        }

        return null;
    }

    /// <summary>
    ///     The open of the earliest of the <paramref name="count" /> last windows of <paramref name="timeframe" /> closed by
    ///     <paramref name="moment" /> (design.md, decision 11): a read of the last <c>N</c> candles starts there. When the
    ///     calendar is shorter, the midnight that starts its first day. <see cref="Always" /> counts back
    ///     <c>count × timeframe</c> from the boundary of UTC not later than the moment.
    /// </summary>
    public DateTimeOffset Back(DateTimeOffset moment, TimeSpan timeframe, int count)
    {
        int wanted = Math.Max(count, 1);
        if (AlwaysOpen)
        {
            return Floor(moment, timeframe) - (timeframe * wanted);
        }

        if (FirstDay is not { } first)
        {
            return moment;
        }

        int found = 0;
        for (DateOnly day = DayOf(moment); day >= first; day = day.AddDays(-1))
        {
            IReadOnlyList<TimeRange> windows = Windows(day, timeframe);
            for (int index = windows.Count - 1; index >= 0; index--)
            {
                if (windows[index].Until > moment)
                {
                    continue;
                }

                found++;
                if (found == wanted)
                {
                    return windows[index].From;
                }
            }
        }

        return MidnightOf(first);
    }

    /// <summary>
    ///     Whether a candle closed at <paramref name="close" /> is a candle of the end of trading (spec trading-calendar
    ///     «Свеча конца торгов»): it closed not earlier than the end of the continuous trading of its day, and an entry at
    ///     the market after it is possible only in the closing auction or the next day. Never for <see cref="Always" />.
    /// </summary>
    public bool EndsTrading(DateTimeOffset close)
    {
        return !AlwaysOpen && SessionOf(DayOf(close)) is { } session && close > session.Start && close >= session.End;
    }

    /// <summary>
    ///     The start of the next main session after <paramref name="moment" />; null when a day before it is not in the
    ///     schedule. <see cref="Always" /> is never closed and has none.
    /// </summary>
    public DateTimeOffset? NextOpen(DateTimeOffset moment)
    {
        if (AlwaysOpen)
        {
            return null;
        }

        for (DateOnly day = DayOf(moment); ; day = day.AddDays(1))
        {
            if (!_days.TryGetValue(day, out TradingDay? known))
            {
                return null;
            }

            if (known.Session is { } session && session.Start > moment)
            {
                return session.Start;
            }
        }
    }

    /// <summary>
    ///     The last main session whose closing auction ended by <paramref name="moment" />: in a session, the session of the
    ///     trading day before. Null when the schedule knows none, and for <see cref="Always" />, which has no sessions.
    /// </summary>
    public MainSession? LastSessionBy(DateTimeOffset moment)
    {
        for (int index = Days.Count - 1; index >= 0; index--)
        {
            if (Days[index].Session is { } session && session.ClosingAuctionEnd <= moment)
            {
                return session;
            }
        }

        return null;
    }

    private static DateTimeOffset Floor(DateTimeOffset moment, TimeSpan interval)
    {
        return new DateTimeOffset(moment.UtcTicks - (moment.UtcTicks % interval.Ticks), TimeSpan.Zero);
    }

    private static DateTimeOffset Ceiling(DateTimeOffset moment, TimeSpan interval)
    {
        DateTimeOffset floor = Floor(moment, interval);
        return floor < moment ? floor + interval : floor;
    }
}
