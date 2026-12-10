using ProfitFox.Domain.ValueObjects.Market;

namespace ProfitFox.Tests.Unit.Domain.ValueObjects.Market;

/// <summary>
///     Change redesign-pair-page, review of group 6: the one rule of the point a window of the open interest and of the
///     long/short ratio starts from (design.md, decision 5) — the last point at or before the start, no older than it by 15
///     minutes, else the first one after it, no later than it by 15 minutes.
/// </summary>
public sealed class WindowCoverTests
{
    private static readonly DateTimeOffset Start = new DateTimeOffset(2026, 11, 22, 14, 32, 0, TimeSpan.Zero);

    private sealed record Point(DateTimeOffset Time);

    [TestCase(0, 3, 0, TestName = "a point at the start")]
    [TestCase(-15, 3, -15, TestName = "a point 15 minutes before the start")]
    [TestCase(-16, 3, 3, TestName = "a point 16 minutes before the start: the first one after it")]
    [TestCase(-62, 3, 3, TestName = "a point an hour before the start: the first one after it")]
    [TestCase(-62, 15, 15, TestName = "the first one 15 minutes after the start")]
    [TestCase(-62, 16, null, TestName = "none within 15 minutes of the start")]
    public void The_point_a_window_starts_from(int beforeMinutes, int afterMinutes, int? chosen)
    {
        var before = new Point(Start.AddMinutes(beforeMinutes));
        var after = new Point(Start.AddMinutes(afterMinutes));

        Point? first = WindowCover.StartPoint(Start, before, after, point => point.Time);

        Assert.That(first?.Time, Is.EqualTo(chosen is { } minutes ? Start.AddMinutes(minutes) : (DateTimeOffset?)null));
    }

    [Test]
    public void Without_points_there_is_no_start()
    {
        Assert.That(WindowCover.StartPoint<Point>(Start, null, null, point => point.Time), Is.Null);
    }
}
