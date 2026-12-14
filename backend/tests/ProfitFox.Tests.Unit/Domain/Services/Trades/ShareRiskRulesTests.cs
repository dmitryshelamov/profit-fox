using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Tests.Unit.Domain.Services.Trades;

/// <summary>
///     Change take-moex-idea-trades, tasks 3.1 and 3.2 (design.md, decision 9): the rules of the set of T-Invest and the day of
///     Moscow (spec trade-risk «Набор риска Т-Инвест», «Без пределов входа нет», «Московские сутки»).
/// </summary>
public sealed class ShareRiskRulesTests
{
    private static readonly TradeSettings Shares = new TradeSettings
    {
        MaxAmount = 20000m,
        MaxOpenTrades = 5,
        MaxTotalAmount = 100000m,
        MaxLossPercent = 3m,
        MaxDayLoss = 5000m,
        FeePercent = 0.05m
    };

    // Spec «Набор сохранён»: the set without the leverage is full.
    [Test]
    public void The_set_of_T_Invest_without_the_leverage_is_full_and_has_no_problems()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TradeSettingsRules.Missing(Shares, Exchange.TInvest), Is.Empty);
            Assert.That(TradeSettingsRules.Check(Shares, Exchange.TInvest), Is.Empty);
            Assert.That(TradeSettingsRules.Missing(Shares, Exchange.Bybit), Is.EqualTo(new[] { "плечо" }), "Bybit needs its leverage");
        });
    }

    // Spec «Комиссия вне границ».
    [Test]
    public void A_fee_of_3_percent_is_refused_at_its_field()
    {
        Assert.That(TradeSettingsRules.Check(Shares with { FeePercent = 3m }, Exchange.TInvest).Select(problem => (problem.Field, problem.Reason)), Is.EqualTo(new[] { ("feePercent", "комиссия брокера — от 0 до 1 %") }));
    }

    // The fee of the broker is a limit of the set: without it the estimates have no rate.
    [Test]
    public void Without_the_fee_of_the_broker_the_set_of_T_Invest_is_not_full()
    {
        Assert.That(TradeSettingsRules.Missing(Shares with { FeePercent = null }, Exchange.TInvest), Is.EqualTo(new[] { "комиссия брокера" }));
    }

    // The set of T-Invest has no leverage and no plan; the loss on a trade is below 50 %, the sums are in roubles.
    [Test]
    public void The_set_of_T_Invest_refuses_a_leverage_a_plan_a_loss_of_50_percent_and_names_the_roubles()
    {
        IReadOnlyList<SettingsProblem> problems = TradeSettingsRules.Check(
            Shares with { Leverage = 2, ProfitProtection = true, MaxLossPercent = 50m, DefaultAmount = 30000m },
            Exchange.TInvest);

        Assert.That(problems.Select(problem => (problem.Field, problem.Reason)), Is.EquivalentTo(new[]
        {
            ("defaultAmount", "сумма по умолчанию больше предела на сделку 20000 ₽"),
            ("leverage", "у акций плеча нет"),
            ("profitProtection", "фиксация прибыли на акции не действует"),
            ("maxLossPercent", "предел потери должен быть меньше 50 %")
        }));
    }

    // The set of Bybit is checked as before.
    [Test]
    public void The_set_of_Bybit_is_checked_as_before()
    {
        var bybit = new TradeSettings { Leverage = 25 };

        Assert.That(TradeSettingsRules.Check(bybit, Exchange.Bybit), Is.EqualTo(TradeSettingsRules.Check(bybit)));
    }

    // Spec «Московские сутки»: the day of T-Invest starts at midnight of Moscow, that of Bybit at midnight of UTC.
    [Test]
    public void The_day_of_T_Invest_starts_at_midnight_of_Moscow()
    {
        var now = new DateTimeOffset(2026, 12, 1, 22, 30, 0, TimeSpan.Zero); // 01:30 of 2 December in Moscow

        Assert.Multiple(() =>
        {
            Assert.That(DayLoss.Start(now, null, Exchange.TInvest), Is.EqualTo(new DateTimeOffset(2026, 12, 1, 21, 0, 0, TimeSpan.Zero)));
            Assert.That(DayLoss.Start(now, null, Exchange.TInvest).Offset, Is.EqualTo(TimeSpan.Zero), "the base takes UTC only");
            Assert.That(DayLoss.Start(now, null, Exchange.Bybit), Is.EqualTo(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)));
            Assert.That(DayLoss.Start(now, now.AddMinutes(-10), Exchange.TInvest), Is.EqualTo(now.AddMinutes(-10)), "a later lift starts it");
        });
    }

    // Spec «Московские сутки»: a trade closed at 23:30 of Moscow the day before does not count.
    [Test]
    public void A_trade_closed_before_midnight_of_Moscow_does_not_count_in_the_day()
    {
        var now = new DateTimeOffset(2026, 12, 2, 7, 0, 0, TimeSpan.Zero);
        var closed = new (DateTimeOffset, decimal)[] { (new DateTimeOffset(2026, 12, 1, 20, 30, 0, TimeSpan.Zero), -900m), (new DateTimeOffset(2026, 12, 1, 21, 30, 0, TimeSpan.Zero), -300m) };

        var day = DayLoss.Count(closed, [-100m], now, null, Exchange.TInvest);

        Assert.That((day.Sum, day.Loss), Is.EqualTo((-400m, 400m)));
    }
}
