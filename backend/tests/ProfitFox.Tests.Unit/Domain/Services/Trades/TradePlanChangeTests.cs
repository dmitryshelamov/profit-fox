using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Unit.Domain.Services.Trades;

/// <summary>
///     Change edit-trade-stop-and-plan, tasks 4.1 and 4.2 (design.md, decision 6; spec trade-profit-protection «Смена рубежей
///     сделки», «Смена трейлинга сделки»): the filled levels stay and count, a level of the same numbers keeps its order, every
///     other order of a level is marked to cancel and a new level gets its order; the problems are told at their rows.
/// </summary>
public sealed class TradePlanChangeTests
{
    private const decimal Entry = 237.42m;

    // SOLUSDT with the step of the quantity of the mockup: 0.4 × 30 % is 0.12.
    private static readonly PairRules Sol = new PairRules("SOLUSDT", 0.01m, 0.01m, 5m, 0.01m, 50m, true);

    // Spec «Рубеж сдвинут».
    [Test]
    public void A_moved_level_marks_its_order_to_cancel_and_writes_the_new_one()
    {
        TradeBook book = Book(new ProfitPlan { Levels = [new ProfitLevel(2m, 50m)] }, (1, 242.17m, 0.2m, TradeOrderStatus.Sent));

        Change(book, [new ProfitLevel(3m, 30m)]);

        Assert.Multiple(() =>
        {
            Assert.That(book.Trade.Plan.Levels, Is.EqualTo(new[] { new ProfitLevel(3m, 30m) }));
            Assert.That(Milestones(book).Select(order => (order.Number, order.Status, order.CancelRequested, order.Price, order.Quantity, order.Level)), Is.EqualTo(new[]
            {
                (2, TradeOrderStatus.Sent, true, (decimal?)242.17m, 0.2m, (int?)1),
                (3, TradeOrderStatus.Pending, false, (decimal?)244.54m, 0.12m, (int?)1)
            }));
        });
    }

    // Spec «Исполненный рубеж остаётся».
    [Test]
    public void A_filled_level_stays_first_and_the_new_level_comes_after_it()
    {
        TradeBook book = Book(new ProfitPlan { Levels = [new ProfitLevel(1m, 50m), new ProfitLevel(2m, 50m)] },
            (1, 239.79m, 0.2m, TradeOrderStatus.Filled), (2, 242.17m, 0.2m, TradeOrderStatus.Sent));

        Change(book, [new ProfitLevel(2.5m, 30m)]);

        Assert.Multiple(() =>
        {
            Assert.That(book.Trade.Plan.Levels, Is.EqualTo(new[] { new ProfitLevel(1m, 50m), new ProfitLevel(2.5m, 30m) }));
            Assert.That(Milestones(book).Select(order => (order.Status, order.CancelRequested, order.Level)), Is.EqualTo(new[]
            {
                (TradeOrderStatus.Filled, false, (int?)1), (TradeOrderStatus.Sent, true, (int?)2), (TradeOrderStatus.Pending, false, (int?)2)
            }));
            Assert.That(Milestones(book).Last().Quantity, Is.EqualTo(0.12m));
        });
    }

    [Test]
    public void A_level_of_the_same_numbers_keeps_its_order_and_only_its_number_of_level()
    {
        TradeBook book = Book(new ProfitPlan { Levels = [new ProfitLevel(1m, 25m), new ProfitLevel(2m, 50m)] },
            (1, 239.79m, 0.1m, TradeOrderStatus.Sent), (2, 242.17m, 0.2m, TradeOrderStatus.Sent));

        Change(book, [new ProfitLevel(2m, 50m)]);

        Assert.That(Milestones(book).Select(order => (order.Price, order.CancelRequested, order.Level)), Is.EqualTo(new[]
        {
            ((decimal?)239.79m, true, (int?)1), ((decimal?)242.17m, false, (int?)1)
        }));
    }

    // Spec «Все рубежи убраны».
    [Test]
    public void Every_level_taken_away_marks_every_order_to_cancel()
    {
        TradeBook book = Book(new ProfitPlan { Levels = [new ProfitLevel(1m, 25m), new ProfitLevel(2m, 50m)], TrailingTrigger = 3m, TrailingDistance = 1m },
            (1, 239.79m, 0.1m, TradeOrderStatus.Sent), (2, 242.17m, 0.2m, TradeOrderStatus.Pending));

        Change(book, [], 3m, 1m);

        Assert.Multiple(() =>
        {
            Assert.That(Milestones(book).All(order => order.CancelRequested), Is.True);
            Assert.That((book.Trade.Plan.Levels.Count, book.Trade.Plan.Trailing), Is.EqualTo((0, true)));
        });
    }

    // Spec «Рубежи сделке без плана».
    [Test]
    public void A_trade_without_a_plan_gets_its_first_level()
    {
        TradeBook book = Book(ProfitPlan.None);

        Change(book, [new ProfitLevel(2m, 50m)]);

        Assert.Multiple(() =>
        {
            Assert.That(book.Trade.Plan, Is.EqualTo(new ProfitPlan { Levels = [new ProfitLevel(2m, 50m)] }));
            Assert.That(Milestones(book).Single().Price, Is.EqualTo(242.17m));
        });
    }

    // Spec «Доли больше позиции».
    [Test]
    public void Shares_with_the_filled_ones_above_100_are_refused()
    {
        TradeBook book = Book(new ProfitPlan { Levels = [new ProfitLevel(1m, 50m)] }, (1, 239.79m, 0.2m, TradeOrderStatus.Filled));

        Assert.That(Problems(book, [new ProfitLevel(2m, 60m)]), Is.EqualTo(new[] { ("levels", "Total") }));
    }

    // Spec «Шестой рубеж».
    [Test]
    public void A_sixth_level_with_the_filled_ones_is_refused()
    {
        TradeBook book = Book(new ProfitPlan { Levels = [new ProfitLevel(0.5m, 10m), new ProfitLevel(1m, 10m)] },
            (1, 238.61m, 0.04m, TradeOrderStatus.Filled), (2, 239.79m, 0.04m, TradeOrderStatus.Filled));

        Assert.That(Problems(book, [new ProfitLevel(2m, 10m), new ProfitLevel(2.5m, 10m), new ProfitLevel(2.8m, 10m), new ProfitLevel(3m, 10m)]),
            Is.EqualTo(new[] { ("levels", "TooMany") }));
    }

    // Spec «Цена уже прошла рубеж».
    [Test]
    public void A_level_the_last_price_has_passed_is_refused_at_its_row()
    {
        TradeBook book = Book(ProfitPlan.None);

        IReadOnlyList<SettingsProblem> problems = TradePlanChange.Check(book, [new ProfitLevel(2m, 20m), new ProfitLevel(1m, 30m)], null, null, Prices(book, [new ProfitLevel(2m, 20m), new ProfitLevel(1m, 30m)]), 241.00m);

        Assert.That(problems, Is.EqualTo(new[] { new SettingsProblem("levels[1]", "Passed", "цена 241 уже прошла рубеж 239.79") }));
    }

    // Spec «Рубеж дальше цели».
    [Test]
    public void A_level_beyond_the_target_is_refused()
    {
        TradeBook book = Book(ProfitPlan.None);

        IReadOnlyList<SettingsProblem> problems = TradePlanChange.Check(book, [new ProfitLevel(4m, 30m)], null, null, Prices(book, [new ProfitLevel(4m, 30m)]), Entry);

        Assert.That(problems, Is.EqualTo(new[] { new SettingsProblem("levels[0]", "Skip", "рубеж дальше цели 245.54") }));
    }

    // Spec «Рубеж меньше минимума».
    [Test]
    public void A_level_below_the_least_of_the_pair_is_refused()
    {
        TradeBook book = Book(ProfitPlan.None);

        Assert.That(Problems(book, [new ProfitLevel(2m, 1m)]), Is.EqualTo(new[] { ("levels[0]", "Skip") }));
    }

    [Test]
    public void A_level_out_of_the_bounds_or_a_repeated_trigger_is_told_at_its_row()
    {
        TradeBook book = Book(ProfitPlan.None);

        Assert.That(Problems(book, [new ProfitLevel(60m, 10m), new ProfitLevel(2m, 10.5m), new ProfitLevel(2m, 10m), new ProfitLevel(2m, 20m)]),
            Is.EqualTo(new[] { ("levels[0]", "Range"), ("levels[1]", "Share"), ("levels[2]", "Repeat"), ("levels[3]", "Repeat") }));
    }

    // Spec «Трейлинг задан наполовину», «Расстояние вне границ».
    [Test]
    public void A_trailing_with_one_number_or_out_of_its_bounds_is_refused()
    {
        TradeBook book = Book(ProfitPlan.None);

        Assert.Multiple(() =>
        {
            Assert.That(Problems(book, [], 2m, null), Is.EqualTo(new[] { ("trailingDistance", "Half") }));
            Assert.That(Problems(book, [], 2m, 25m), Is.EqualTo(new[] { ("trailingDistance", "Range") }));
        });
    }

    // Spec «Трейлинг сделке без плана».
    [Test]
    public void A_trailing_given_to_a_trade_without_a_plan_is_to_send()
    {
        TradeBook book = Book(ProfitPlan.None);

        Change(book, [], 2m, 1m);

        Assert.That((book.Trade.Plan.Trailing, book.Trade.Trailing), Is.EqualTo((true, TrailingState.None)));
    }

    private static TradeBook Book(ProfitPlan plan, params (int Level, decimal Price, decimal Quantity, TradeOrderStatus Status)[] levels)
    {
        Trade trade = TradeGenerator.Long(plan: plan);
        var fills = new List<TradeFill> { new TradeFill("e1", trade.Id, TradeSide.Long, Entry, trade.Quantity, 0.05m, FillKind.Entry, null, TradeGenerator.Click.AddSeconds(1)) };
        trade.Apply(fills);
        List<TradeOrder> orders = [TradeGenerator.Order(trade, 1, TradeOrderPurpose.Entry, status: TradeOrderStatus.Filled)];
        orders.AddRange(levels.Select((level, index) => TradeGenerator.Milestone(trade, index + 2, level.Level, level.Price, level.Quantity, level.Status)));
        return new TradeBook(trade, orders, fills, new HashSet<string>());
    }

    private static void Change(TradeBook book, IReadOnlyList<ProfitLevel> levels, decimal? trailingTrigger = null, decimal? trailingDistance = null)
    {
        Assert.That(TradePlanChange.Check(book, levels, trailingTrigger, trailingDistance, Prices(book, levels, trailingTrigger, trailingDistance), Entry), Is.Empty);
        TradePlanChange.Apply(book, levels, trailingTrigger, trailingDistance, Prices(book, levels, trailingTrigger, trailingDistance), TradeGenerator.Click.AddMinutes(5));
    }

    private static IEnumerable<(string Field, string Code)> Problems(TradeBook book, IReadOnlyList<ProfitLevel> levels, decimal? trailingTrigger = null, decimal? trailingDistance = null)
    {
        return TradePlanChange.Check(book, levels, trailingTrigger, trailingDistance, Prices(book, levels, trailingTrigger, trailingDistance), Entry).Select(problem => (problem.Field, problem.Code));
    }

    private static ProfitPlanPricing Prices(TradeBook book, IReadOnlyList<ProfitLevel> levels, decimal? trailingTrigger = null, decimal? trailingDistance = null)
    {
        ProfitPlan plan = TradePlanChange.Plan(book, levels, trailingTrigger, trailingDistance);
        return ProfitPlanPrices.Of(plan, book.Trade.Side, Entry, 0.00055m, book.Trade.Target, book.Trade.Numbers.Entered, Sol);
    }

    private static IReadOnlyList<TradeOrder> Milestones(TradeBook book)
    {
        return [.. book.Orders.Where(order => order.Purpose == TradeOrderPurpose.Milestone).OrderBy(order => order.Number)];
    }
}
