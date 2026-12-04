using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Unit.Domain.Services.Trades;

/// <summary>
///     Change add-to-trade, tasks 2.4 and 2.6: the count of an add to the position and its checks (design.md, decisions 2 and
///     12; spec idea-trades «Расчёт добавки», «Проверки добавки»; spec trade-risk «Предел суммы на сделку», «Предел общей
///     суммы», «Свободные деньги»; spec manual-trades «Добавка к ручной сделке»).
/// </summary>
public sealed partial class EntryCalculatorTests
{
    private static readonly PairRules Btc = new PairRules("BTCUSDT", 0.001m, 0.001m, 5m, 0.1m, 100m, true);

    private static TradeSettings AddSettings => Settings with { MaxAmount = 300m };

    // Spec idea-trades «Расчёт добавки в плюсе».
    [Test]
    public void An_add_of_105_USDT_to_a_long_at_105000_is_0_001_with_the_mean_102500_and_the_stop_99425()
    {
        AddCalculation count = EntryCalculator.CountAdd(AddOf(TradeGenerator.OpenBtc(until: TradeGenerator.Click.AddHours(3)), 105m));
        Assert.Multiple(() =>
        {
            Assert.That(count.Passed, Is.True, string.Join("; ", count.Checks.Where(check => !check.Passed).Select(check => check.Text)));
            Assert.That(count.Quantity, Is.EqualTo(0.001m));
            Assert.That((count.AmountBefore, count.AmountAfter), Is.EqualTo((100m, 205m)));
            Assert.That((count.AverageBefore, count.AverageAfter), Is.EqualTo(((decimal?)100000m, (decimal?)102500m)));
            Assert.That((count.StopBefore, count.StopSourceBefore), Is.EqualTo((97000m, StopSource.Limit)));
            Assert.That((count.StopAfter, count.StopSourceAfter, count.LossLimit), Is.EqualTo((99425m, StopSource.Limit, (decimal?)3m)));
            Assert.That(count.LossAtStopGross, Is.EqualTo(-6.15m));
            Assert.That(count.LossAtStop, Is.LessThan(-6.15m));
            Assert.That(count.HeldAfter, Is.EqualTo(0.002m));
        });
    }

    [Test]
    public void The_checks_of_an_add_go_in_their_order()
    {
        Assert.That(
            EntryCalculator.CountAdd(AddOf(TradeGenerator.OpenBtc(), 105m)).Checks.Select(check => check.Code),
            Is.EqualTo(new[] { "open", "halt", "trader", "amount", "total", "free", "time", "levels", "pair", "key", "margin", "minimum", "liquidation" }));
    }

    // Spec idea-trades «Проверка не прошла»; spec trade-risk «Добавка больше остатка предела».
    [Test]
    public void An_add_beyond_the_limit_of_the_amount_of_a_trade_is_counted_whole_and_refused_with_what_is_left()
    {
        AddCalculation count = EntryCalculator.CountAdd(AddOf(TradeGenerator.OpenBtc(amount: 150m), 100m, Settings, price: 100000m));
        EntryCheck amount = count.Checks.Single(check => check.Code == "amount");
        Assert.Multiple(() =>
        {
            Assert.That(amount.Passed, Is.False);
            Assert.That(amount.Text, Is.EqualTo("Сделка стала бы 250 USDT при пределе 200; добавить можно до 50 USDT"));
            Assert.That(count.AmountLeft, Is.EqualTo(50m));
            Assert.That(count.Quantity, Is.EqualTo(0.001m));
            Assert.That(count.AverageAfter, Is.Not.Null);
        });
    }

    // Spec trade-risk «Добавка в пределе».
    [Test]
    public void An_add_within_the_limit_of_the_amount_of_a_trade_passes()
    {
        Assert.That(AddChecked(AddOf(TradeGenerator.OpenBtc(amount: 150m), 50m, Settings), "amount").Passed, Is.True);
    }

    // Spec idea-trades «Количество ноль».
    [Test]
    public void An_add_of_5_USDT_at_105000_is_below_the_least_of_the_pair()
    {
        AddCalculation count = EntryCalculator.CountAdd(AddOf(TradeGenerator.OpenBtc(), 5m));
        Assert.Multiple(() =>
        {
            Assert.That(count.Quantity, Is.EqualTo(0m));
            Assert.That(count.Checks.Single(check => check.Code == "minimum").Text, Is.EqualTo("Сумма меньше минимума биржи для пары"));
            Assert.That(count.Passed, Is.False);
        });
    }

    // Spec idea-trades «Стоп-кран».
    [Test]
    public void An_add_under_the_emergency_stop_is_refused()
    {
        EntryCheck halt = AddChecked(AddOf(TradeGenerator.OpenBtc(), 105m, counters: new EntryCounters(true, true, 1, 100m, true)), "halt");
        Assert.That((halt.Passed, halt.Text), Is.EqualTo((false, "Добавка запрещена стоп-краном")));
    }

    // Spec idea-trades «Цена за стопом».
    [Test]
    public void An_add_with_the_price_past_the_stop_is_refused()
    {
        EntryCheck levels = AddChecked(AddOf(TradeGenerator.OpenBtc(), 105m, price: 96900m), "levels");
        Assert.That((levels.Passed, levels.Text), Is.EqualTo((false, "Цена 96900 прошла стоп сделки 97000")));
    }

    // Spec idea-trades «Близко к сроку».
    [Test]
    public void An_add_nearer_the_end_than_the_margin_is_refused()
    {
        Trade trade = TradeGenerator.OpenBtc(until: TradeGenerator.Click.AddMinutes(30));
        EntryCheck time = AddChecked(AddOf(trade, 105m, now: TradeGenerator.Click.AddMinutes(30).AddSeconds(-40)), "time");
        Assert.That((time.Passed, time.Text), Is.EqualTo((false, "До срока сделки меньше запаса 1 мин")));
    }

    // Review of the main session: an add waits for the end of the entry, whose fills it would otherwise be taken for.
    [Test]
    public void An_add_while_the_entry_still_fills_is_refused()
    {
        Trade trade = TradeGenerator.OpenBtc();
        EntryCheck open = AddChecked(AddOf(trade, 105m, orders: [TradeGenerator.Order(trade, 1, TradeOrderPurpose.Entry, status: TradeOrderStatus.Sent)]), "open");
        Assert.That((open.Passed, open.Text), Is.EqualTo((false, "Вход сделки ещё не исполнился целиком")));
    }

    // Spec idea-trades «Прошлая добавка не исполнилась».
    [Test]
    public void An_add_while_another_waits_is_refused()
    {
        Trade trade = TradeGenerator.OpenBtc();
        EntryCheck open = AddChecked(AddOf(trade, 105m, orders: [TradeGenerator.Order(trade, 1, TradeOrderPurpose.Entry, status: TradeOrderStatus.Filled), TradeGenerator.Add(trade, 2, 105m, 105000m, 0.001m, TradeOrderStatus.Sent)]), "open");
        Assert.That((open.Passed, open.Text), Is.EqualTo((false, "Прошлая добавка ещё не исполнилась")));
    }

    // Spec idea-trades «Сделка не открыта».
    [Test]
    public void An_add_to_a_trade_not_open_is_refused()
    {
        EntryCheck open = AddChecked(AddOf(TradeGenerator.Long(symbol: "BTCUSDT"), 105m), "open");
        Assert.That((open.Passed, open.Text), Is.EqualTo((false, "Добавка — только к открытой сделке")));
    }

    // Spec trade-risk «Добавка не помещается».
    [Test]
    public void An_add_beyond_the_limit_of_the_amount_in_all_trades_is_refused()
    {
        EntryCheck total = AddChecked(AddOf(TradeGenerator.OpenBtc(), 100m, counters: new EntryCounters(false, true, 3, 950m, true)), "total");
        Assert.That((total.Passed, total.Text), Is.EqualTo((false, "В сделках было бы 1 050 USDT при пределе 1 000")));
    }

    // Spec trade-risk «Залог добавки».
    [Test]
    public void An_add_whose_margin_is_more_than_the_free_money_is_refused()
    {
        EntryCheck free = AddChecked(AddOf(TradeGenerator.OpenBtc(), 90m, free: 20m), "free");
        Assert.That((free.Passed, free.Text), Is.EqualTo((false, "Свободных USDT не хватает: свободно 20 USDT, а нужно около 30")));
    }

    // Spec manual-trades «Ручная сделка без срока».
    [Test]
    public void An_add_to_a_trade_by_hand_without_an_end_passes_the_margin_of_the_end()
    {
        EntryCheck time = AddChecked(AddOf(TradeGenerator.OpenBtc(manual: true), 105m), "time");
        Assert.That((time.Passed, time.Text), Is.EqualTo((true, "Срока нет — запас до срока не нужен")));
    }

    // Spec manual-trades «Введённый стоп ближе предела после добавки».
    [Test]
    public void An_add_to_a_trade_by_hand_keeps_its_typed_stop_nearer_than_the_limit()
    {
        AddCalculation count = EntryCalculator.CountAdd(AddOf(TradeGenerator.OpenBtc(manual: true, stop: 99500m, stopSource: StopSource.Idea, ideaStop: 99500m), 105m));
        Assert.That((count.StopAfter, count.StopSourceAfter), Is.EqualTo((99500m, StopSource.Idea)));
    }

    // Spec trade-risk «Стоп руками»: the count tells the loss at it for the whole position.
    [Test]
    public void An_add_to_a_trade_with_a_stop_by_hand_counts_the_loss_at_it_for_the_whole_position()
    {
        Trade trade = TradeGenerator.OpenBtc();
        trade.SetHandStop(96000m, 0.1m);
        AddCalculation count = EntryCalculator.CountAdd(AddOf(trade, 105m));
        Assert.That((count.StopAfter, count.StopSourceAfter, count.LossAtStopGross), Is.EqualTo((96000m, StopSource.Hand, (decimal?)-13m)));
    }

    // Design.md, decision 5: the level not filled yet, before and after the add.
    [Test]
    public void An_add_tells_the_levels_not_filled_from_the_new_mean_on_all_the_entries()
    {
        var plan = new ProfitPlan { Levels = [new ProfitLevel(1m, 50m), new ProfitLevel(2m, 50m)] };
        Trade trade = TradeGenerator.OpenBtc(plan: plan, quantity: 0.002m, amount: 200m);
        TradeOrder[] orders =
        [
            TradeGenerator.Order(trade, 1, TradeOrderPurpose.Entry, status: TradeOrderStatus.Filled),
            TradeGenerator.Milestone(trade, 2, 1, 101000m, 0.001m, TradeOrderStatus.Filled),
            TradeGenerator.Milestone(trade, 3, 2, 102000m, 0.001m)
        ];
        AddCalculation count = EntryCalculator.CountAdd(AddOf(trade, 210m, settings: AddSettings with { MaxAmount = 1000m }, orders: orders));
        Assert.That(count.Levels, Is.EqualTo(new[] { new AddLevel(2, 2m, 102000m, 0.001m, 104550m, 0.002m) }));
    }

    private static EntryCheck AddChecked(AddInput input, string code)
    {
        return EntryCalculator.CountAdd(input).Checks.Single(check => check.Code == code);
    }

    private static AddInput AddOf(
        Trade trade,
        decimal amount,
        TradeSettings? settings = null,
        EntryCounters? counters = null,
        decimal price = 105000m,
        DateTimeOffset? now = null,
        IReadOnlyCollection<TradeOrder>? orders = null,
        decimal free = 1000m)
    {
        return new AddInput(
            trade,
            orders ?? [TradeGenerator.Order(trade, 1, TradeOrderPurpose.Entry, status: TradeOrderStatus.Filled)],
            settings ?? AddSettings,
            amount,
            new EntryAccount(trade.AccountId!.Value, trade.AccountName, null, "ISOLATED_MARGIN", [], free),
            price,
            Btc,
            counters ?? new EntryCounters(false, true, 1, 100m, true),
            now ?? TradeGenerator.Click.AddMinutes(10));
    }
}
