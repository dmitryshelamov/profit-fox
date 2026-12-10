namespace ProfitFox.Domain.ValueObjects.Market;

/// <summary>
///     The rule of the cover of a window by points that come less often than the minutes (change redesign-pair-page,
///     design.md, decision 5): the open interest and the long/short ratio, a point every five minutes. A change of a window
///     is counted only when its newest point lies inside the window and the span from the point at its start to the newest
///     one is at least <see cref="Least" /> of the window; otherwise a window of 5 minutes would hold a change of a point
///     12 minutes old, or one of 15 minutes a change of 4.
/// </summary>
public static class WindowCover
{
    /// <summary>
    ///     The least part of a window the span between its first and its newest point must cover.
    /// </summary>
    public const double Least = 0.5;

    /// <summary>
    ///     How far from the start of a window its first point may be: before it for the last point at or before the start,
    ///     after it for the first point after the start.
    /// </summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(15);

    /// <summary>
    ///     Whether the points <paramref name="first" /> and <paramref name="newest" /> cover the window of
    ///     <paramref name="length" /> that starts at <paramref name="start" />.
    /// </summary>
    /// <summary>
    ///     The point the change of a window that starts at <paramref name="start" /> is counted from: the last point at or
    ///     before the start, <paramref name="atOrBefore" />, when it is no older than the start by <see cref="Grace" />;
    ///     otherwise the first point after the start, <paramref name="firstAfter" />, when it is no later than the start by
    ///     <see cref="Grace" />; otherwise none. The windows of the open interest and of the long/short ratio both take it.
    /// </summary>
    public static T? StartPoint<T>(DateTimeOffset start, T? atOrBefore, T? firstAfter, Func<T, DateTimeOffset> time)
        where T : class
    {
        if (atOrBefore is not null && time(atOrBefore) <= start && time(atOrBefore) >= start - Grace)
        {
            return atOrBefore;
        }

        return firstAfter is not null && time(firstAfter) > start && time(firstAfter) <= start + Grace ? firstAfter : null;
    }

    public static bool Covers(DateTimeOffset start, TimeSpan length, DateTimeOffset first, DateTimeOffset newest)
    {
        return newest > start && newest - first >= length * Least;
    }
}
