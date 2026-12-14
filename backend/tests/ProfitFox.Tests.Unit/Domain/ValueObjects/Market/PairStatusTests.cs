using ProfitFox.Domain.ValueObjects.Market;

namespace ProfitFox.Tests.Unit.Domain.ValueObjects.Market;

/// <summary>
///     Change redesign-pair-page, task 4.1: spec pair-summary «Статус по цене и OI» — the status of a term from the change of
///     the price and the change of the open interest over it, as fractions.
/// </summary>
public sealed class PairStatusTests
{
    // Scenario «Набор лонгов».
    [Test]
    public void A_rising_price_and_a_rising_open_interest_open_longs()
    {
        Assert.That(PairStatuses.Of(0.024m, 0.035m), Is.EqualTo(PairStatus.LongsOpening));
    }

    // Scenario «Набор шортов».
    [Test]
    public void A_falling_price_and_a_rising_open_interest_open_shorts()
    {
        Assert.That(PairStatuses.Of(-0.018m, 0.022m), Is.EqualTo(PairStatus.ShortsOpening));
    }

    // Scenario «Закрытие шортов».
    [Test]
    public void A_rising_price_and_a_falling_open_interest_close_shorts()
    {
        Assert.That(PairStatuses.Of(0.044m, -0.012m), Is.EqualTo(PairStatus.ShortsClosing));
    }

    // Scenario «Закрытие лонгов».
    [Test]
    public void A_falling_price_and_a_falling_open_interest_close_longs()
    {
        Assert.That(PairStatuses.Of(-0.030m, -0.026m), Is.EqualTo(PairStatus.LongsClosing));
    }

    // Scenario «Движения нет».
    [Test]
    public void A_price_that_moved_by_0_04_percent_gives_no_status()
    {
        Assert.That(PairStatuses.Of(0.0004m, 0.015m), Is.Null);
    }

    [Test]
    public void An_open_interest_that_moved_by_less_than_0_1_percent_gives_no_status()
    {
        Assert.That(PairStatuses.Of(0.02m, -0.0009m), Is.Null);
    }

    // Scenario «OI неизвестен».
    [Test]
    public void An_empty_change_of_the_open_interest_or_of_the_price_gives_no_status()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PairStatuses.Of(0.02m, null), Is.Null);
            Assert.That(PairStatuses.Of(null, 0.02m), Is.Null);
        });
    }

    // The bound: a change of exactly 0.1 % is a move.
    [Test]
    public void Changes_of_exactly_0_1_percent_give_a_status()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PairStatuses.Threshold, Is.EqualTo(0.001m));
            Assert.That(PairStatuses.Of(0.001m, 0.001m), Is.EqualTo(PairStatus.LongsOpening));
            Assert.That(PairStatuses.Of(-0.001m, -0.001m), Is.EqualTo(PairStatus.LongsClosing));
            Assert.That(PairStatuses.Of(0.000999m, 0.001m), Is.Null);
        });
    }
}
