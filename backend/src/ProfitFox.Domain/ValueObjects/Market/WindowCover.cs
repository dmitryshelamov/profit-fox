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
    ///     Whether the points <paramref name="first" /> and <paramref name="newest" /> cover the window of
    ///     <paramref name="length" /> that starts at <paramref name="start" />.
    /// </summary>
    public static T? StartPoint<T>(DateTimeOffset start, T? atOrBefore, T? firstAfter, Func<T, DateTimeOffset> time)
        where T : class
    {
        throw new NotImplementedException();
    }

    public static bool Covers(DateTimeOffset start, TimeSpan length, DateTimeOffset first, DateTimeOffset newest)
    {
        return newest > start && newest - first >= length * Least;
    }
}
