using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Tests.Unit.Domain.Services.Trades;

/// <summary>
///     Change add-profit-protection, task 3.1: the prices of the plan (design.md, decision 3; spec trade-profit-protection
///     «Цена безубытка», «План сделки», «Заявки рубежей», «Рубеж, который не ставится», «Трейлинг-стоп»).
/// </summary>
public sealed class ProfitPlanPricesTests
{
    private const decimal Taker = 0.00055m;

    private static readonly PairRules Pair = new PairRules("SOLUSDT", 0.1m, 0.1m, 5m, 0.01m, 50m, true);

    private static readonly ProfitPlan Plan = new ProfitPlan
    {
        BreakevenTrigger = 0.3m,
        Levels = [new ProfitLevel(1m, 50m)],
        TrailingTrigger = 1m,
        TrailingDistance = 0.5m
    };

    // Spec «Безубыток лонга».
    [Test]
    public void The_breakeven_of_a_long_at_100_with_the_taker_fee_is_100_11_after_100_30()
    {
        ProfitPlanPricing prices = ProfitPlanPrices.Of(Plan, TradeSide.Long, 100m, Taker, null, 0.4m, Pair);
        Assert.That((prices.BreakevenTrigger, prices.Breakeven), Is.EqualTo(((decimal?)100.30m, (decimal?)100.11m)));
    }

    // Spec «Безубыток шорта».
    [Test]
    public void The_breakeven_of_a_short_at_100_is_99_89()
    {
        ProfitPlanPricing prices = ProfitPlanPrices.Of(Plan, TradeSide.Short, 100m, Taker, null, 0.4m, Pair);
        Assert.That((prices.BreakevenTrigger, prices.Breakeven), Is.EqualTo(((decimal?)99.70m, (decimal?)99.89m)));
    }

    // Spec «Цены от фактического входа».
    [Test]
    public void The_level_is_counted_from_the_price_the_entry_filled_at()
    {
        ProfitPlanPricing prices = ProfitPlanPrices.Of(Plan, TradeSide.Long, 100.20m, Taker, null, 0.4m, Pair);
        Assert.That(prices.Levels.Single().Price, Is.EqualTo(101.20m));
    }

    // Spec «Два рубежа».
    [Test]
    public void Two_levels_of_a_quarter_of_0_4_sell_0_1_each_at_their_prices()
    {
        var plan = new ProfitPlan { Levels = [new ProfitLevel(0.5m, 25m), new ProfitLevel(1m, 25m)] };
        ProfitPlanPricing prices = ProfitPlanPrices.Of(plan, TradeSide.Long, 100m, Taker, null, 0.4m, Pair);
        Assert.That(prices.Levels, Is.EqualTo(new[]
        {
            new ProfitLevelPrice(1, 0.5m, 25m, 100.50m, 0.1m, null),
            new ProfitLevelPrice(2, 1m, 25m, 101.00m, 0.1m, null)
        }));
    }

    // Spec «Количество по шагу».
    [Test]
    public void The_quantity_of_a_level_goes_down_to_the_step()
    {
        ProfitPlanPricing prices = ProfitPlanPrices.Of(Plan, TradeSide.Long, 100m, Taker, null, 0.37m, Pair);
        Assert.That(prices.Levels.Single().Quantity, Is.EqualTo(0.1m));
    }

    // Spec «Рубеж дальше цели».
    [Test]
    public void A_level_at_or_beyond_the_target_is_not_placed()
    {
        var plan = new ProfitPlan { Levels = [new ProfitLevel(5m, 50m), new ProfitLevel(3m, 25m)] };
        ProfitPlanPricing prices = ProfitPlanPrices.Of(plan, TradeSide.Long, 100m, Taker, 103m, 0.4m, Pair);
        Assert.That(prices.Levels.Select(level => level.Skip), Is.EqualTo(new[] { "дальше цели 103", "дальше цели 103" }));
        Assert.That(ProfitPlanPrices.Of(plan, TradeSide.Short, 100m, Taker, 96m, 0.4m, Pair).Levels.Select(level => level.Skip), Is.EqualTo(new[] { "дальше цели 96", null }));
    }

    // Spec «Меньше минимума».
    [Test]
    public void A_level_below_the_least_quantity_or_value_of_the_pair_is_not_placed()
    {
        ProfitPlanPricing prices = ProfitPlanPrices.Of(Plan, TradeSide.Long, 100m, Taker, null, 0.1m, Pair);
        Assert.That((prices.Levels.Single().Quantity, prices.Levels.Single().Skip), Is.EqualTo((0m, "меньше минимума пары 0.1")));
        PairRules expensive = Pair with { MinNotional = 50m };
        Assert.That(ProfitPlanPrices.Of(Plan, TradeSide.Long, 100m, Taker, null, 0.4m, expensive).Levels.Single().Skip, Is.EqualTo("меньше минимума пары 0.1"));
    }

    // Spec «Трейлинг включился»: after +1 % at 100, 0.50 from the best price.
    [Test]
    public void The_trailing_starts_at_the_trigger_and_keeps_its_distance_in_the_price()
    {
        ProfitPlanPricing prices = ProfitPlanPrices.Of(Plan, TradeSide.Long, 100m, Taker, null, 0.4m, Pair);
        Assert.That((prices.TrailingActive, prices.TrailingDistance), Is.EqualTo(((decimal?)101.00m, (decimal?)0.50m)));
        ProfitPlanPricing shortPrices = ProfitPlanPrices.Of(Plan, TradeSide.Short, 100m, Taker, null, 0.4m, Pair);
        Assert.That((shortPrices.TrailingActive, shortPrices.TrailingDistance), Is.EqualTo(((decimal?)99.00m, (decimal?)0.50m)));
    }

    [Test]
    public void The_distance_of_the_trailing_is_at_least_one_step_of_the_price()
    {
        ProfitPlanPricing prices = ProfitPlanPrices.Of(Plan with { TrailingDistance = 0.1m }, TradeSide.Long, 1.0m, Taker, null, 100m, Pair);
        Assert.That(prices.TrailingDistance, Is.EqualTo(0.01m));
    }

    // The mockup of the dialog: 237.40 gives 237.67 after 238.11, 239.77 and 242.15, 1.19 after 239.77.
    [Test]
    public void The_prices_of_the_mockup_of_the_entry_dialog()
    {
        ProfitPlan plan = Plan with { Levels = [new ProfitLevel(1m, 50m), new ProfitLevel(2m, 25m)] };
        ProfitPlanPricing prices = ProfitPlanPrices.Of(plan, TradeSide.Long, 237.40m, Taker, 245.54m, 0.4m, Pair);
        Assert.Multiple(() =>
        {
            Assert.That((prices.Breakeven, prices.BreakevenTrigger), Is.EqualTo(((decimal?)237.67m, (decimal?)238.11m)));
            Assert.That(prices.Levels.Select(level => (level.Price, level.Quantity)), Is.EqualTo(new[] { (239.77m, 0.2m), (242.15m, 0.1m) }));
            Assert.That((prices.TrailingDistance, prices.TrailingActive), Is.EqualTo(((decimal?)1.19m, (decimal?)239.77m)));
        });
    }

    // The rounding of the breakeven goes toward the profit: the move to it is never less than both fees counted on the price
    // of the entry, as design.md, decision 3 counts them. (The fee of the exit at the breakeven itself is a little more —
    // tasks.md, «Открыто после применения».)
    [TestCase(TradeSide.Long, 237.40, 0.00055)]
    [TestCase(TradeSide.Short, 237.40, 0.00055)]
    [TestCase(TradeSide.Long, 1.4126, 0.0002)]
    [TestCase(TradeSide.Short, 0.39127, 0.00055)]
    [TestCase(TradeSide.Long, 99999.95, 0.00055)]
    public void The_rounding_of_the_breakeven_never_takes_it_below_the_fees(TradeSide side, decimal entry, decimal entryFee)
    {
        PairRules rules = Pair with { TickSize = entry < 1 ? 0.00001m : entry < 10 ? 0.0001m : 0.01m };
        decimal breakeven = ProfitPlanPrices.Of(new ProfitPlan { BreakevenTrigger = 0.3m }, side, entry, entryFee, null, 1m, rules).Breakeven!.Value;
        decimal outcome = (breakeven - entry) * (int)side - entry * (entryFee + Taker);
        Assert.That(outcome, Is.GreaterThanOrEqualTo(0m));
        Assert.That(outcome, Is.LessThan(rules.TickSize));
        Assert.That(breakeven % rules.TickSize, Is.Zero);
    }

    [Test]
    public void Parts_not_set_give_no_prices()
    {
        ProfitPlanPricing prices = ProfitPlanPrices.Of(ProfitPlan.None, TradeSide.Long, 100m, Taker, null, 0.4m, Pair);
        Assert.That((prices.Breakeven, prices.BreakevenTrigger, prices.Levels.Count, prices.TrailingActive, prices.TrailingDistance), Is.EqualTo(((decimal?)null, (decimal?)null, 0, (decimal?)null, (decimal?)null)));
    }

    // Review of the main session, finding 9: a price rounded to the nearest step never lands on the entry or on its loss
    // side — a level, the trigger of the breakeven and the start of the trailing are at least a step beyond the entry.
    [TestCase(TradeSide.Long, 1.0051, 1.010)]
    [TestCase(TradeSide.Short, 1.0049, 1.000)]
    public void A_price_of_the_plan_is_on_the_first_step_beyond_the_entry_or_further(TradeSide side, decimal entry, decimal expected)
    {
        PairRules coarse = Pair with { TickSize = 0.005m };
        var plan = new ProfitPlan { Levels = [new ProfitLevel(0.1m, 50m)], TrailingTrigger = 0.1m, TrailingDistance = 0.1m };
        ProfitPlanPricing prices = ProfitPlanPrices.Of(plan, side, entry, Taker, null, 100m, coarse);
        Assert.That((prices.Levels.Single().Price, prices.TrailingActive), Is.EqualTo((expected, (decimal?)expected)));
    }

    // Finding 2: with a coarse step the trigger would round onto the breakeven; it is kept a step beyond it.
    [TestCase(TradeSide.Long, 1.003, 1.002)]
    [TestCase(TradeSide.Short, 0.997, 0.998)]
    public void The_trigger_of_the_breakeven_is_at_least_a_step_beyond_the_breakeven(TradeSide side, decimal trigger, decimal breakeven)
    {
        PairRules coarse = Pair with { TickSize = 0.001m };
        ProfitPlanPricing prices = ProfitPlanPrices.Of(new ProfitPlan { BreakevenTrigger = 0.2m }, side, 1.000m, Taker, null, 100m, coarse);
        Assert.That((prices.BreakevenTrigger, prices.Breakeven), Is.EqualTo(((decimal?)trigger, (decimal?)breakeven)));
    }
}

