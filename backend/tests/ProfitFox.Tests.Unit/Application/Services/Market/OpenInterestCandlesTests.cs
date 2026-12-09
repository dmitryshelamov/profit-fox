using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Tests.Unit.Application.Services.Market;

/// <summary>
///     Change redesign-pair-page, task 7.2: spec pair-indicators «OI свечами» — the open interest of a candle opens at the
///     last point before it, closes at the last point inside it, and its high and low hold the open and the points inside; a
///     candle without a point inside has none.
/// </summary>
public sealed class OpenInterestCandlesTests
{
    private static readonly DateTimeOffset Fourteen = new DateTimeOffset(2026, 12, 8, 14, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    // Scenario «Час из двенадцати точек».
    [Test]
    public void A_candle_opens_at_the_last_point_before_it_and_closes_at_the_last_point_inside()
    {
        decimal[] inside = [1.12m, 1.16m, 1.13m, 1.08m, 1.09m, 1.11m, 1.12m, 1.15m, 1.13m, 1.12m, 1.13m, 1.14m];
        List<OpenInterestPoint> points = [new OpenInterestPoint(Fourteen.AddMinutes(-5), 1.10m)];
        points.AddRange(inside.Select((value, index) => new OpenInterestPoint(Fourteen.AddMinutes(index * 5), value)));

        IReadOnlyList<OpenInterestCandle> candles = OpenInterestCandles.Of(points, Hour, Fourteen);

        Assert.That(candles, Is.EqualTo(new[] { new OpenInterestCandle(Fourteen, 1.10m, 1.16m, 1.08m, 1.14m) }));
    }

    [Test]
    public void The_open_holds_the_high_and_the_low_when_the_points_inside_do_not_reach_it()
    {
        IReadOnlyList<OpenInterestCandle> candles = OpenInterestCandles.Of(
            [new OpenInterestPoint(Fourteen.AddMinutes(-5), 2.0m), new OpenInterestPoint(Fourteen.AddMinutes(10), 1.5m), new OpenInterestPoint(Fourteen.AddMinutes(20), 1.6m)],
            Hour,
            Fourteen);

        Assert.That(candles.Single(), Is.EqualTo(new OpenInterestCandle(Fourteen, 2.0m, 2.0m, 1.5m, 1.6m)));
    }

    // Spec «OI свечами»: a candle without points inside is not drawn; the next one opens at the last point before it.
    [Test]
    public void A_candle_without_a_point_inside_has_none_and_the_next_opens_at_the_last_point_before_it()
    {
        IReadOnlyList<OpenInterestCandle> candles = OpenInterestCandles.Of(
            [new OpenInterestPoint(Fourteen.AddMinutes(50), 3m), new OpenInterestPoint(Fourteen.AddHours(2).AddMinutes(5), 4m)],
            Hour,
            Fourteen);

        Assert.That(candles.Select(candle => candle.Time), Is.EqualTo(new[] { Fourteen, Fourteen.AddHours(2) }));
        Assert.That(candles[1], Is.EqualTo(new OpenInterestCandle(Fourteen.AddHours(2), 3m, 4m, 3m, 4m)));
    }

    // At the start of the history there is no point before the first candle: it opens at its first point inside.
    [Test]
    public void The_first_candle_of_the_history_opens_at_its_first_point()
    {
        IReadOnlyList<OpenInterestCandle> candles = OpenInterestCandles.Of(
            [new OpenInterestPoint(Fourteen.AddMinutes(30), 5m), new OpenInterestPoint(Fourteen.AddMinutes(35), 6m)],
            Hour,
            Fourteen);

        Assert.That(candles.Single(), Is.EqualTo(new OpenInterestCandle(Fourteen, 5m, 6m, 5m, 6m)));
    }

    // The points before the first candle only open it: they make no candle of their own.
    [Test]
    public void The_points_before_the_window_make_no_candle()
    {
        IReadOnlyList<OpenInterestCandle> candles = OpenInterestCandles.Of(
            [new OpenInterestPoint(Fourteen.AddMinutes(-30), 1m), new OpenInterestPoint(Fourteen.AddMinutes(-5), 2m), new OpenInterestPoint(Fourteen.AddMinutes(5), 3m)],
            Hour,
            Fourteen);

        Assert.That(candles, Is.EqualTo(new[] { new OpenInterestCandle(Fourteen, 2m, 3m, 2m, 3m) }));
    }
}
