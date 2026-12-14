using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Unit.Domain.Services.Trades;

/// <summary>
///     Change edit-trade-stop-and-plan, tasks 2.1 and 2.2, as change hand-stop-over-loss-limit, task 2.2, rewrote them: the
///     owner sets the stop of one open trade by hand, it stands as typed — no limit of the loss cuts it — and the stop of the
///     idea at the click stays; the stop in force is the nearer of the stop of the trade and the breakeven (design.md,
///     decision 2; spec trade-risk «Стоп идеи сделки», trade-profit-protection «Стоп идеи сделки и безубыток»).
/// </summary>
public sealed class TradeIdeaStopTests
{
    private const decimal Tick = 0.01m;

    // Spec «Стоп ближе».
    [Test]
    public void A_nearer_stop_set_by_hand_is_the_stop_of_the_trade_and_goes_to_the_exchange()
    {
        Trade trade = Sol();
        Assert.Multiple(() =>
        {
            Assert.That(trade.SetHandStop(233.00m, Tick), Is.True);
            Assert.That((trade.Stop, trade.StopSource, trade.IdeaStop), Is.EqualTo((233.00m, StopSource.Hand, (decimal?)231.38m)));
            Assert.That(trade.StopMoved, Is.True);
        });
    }

    // Spec «Стоп дальше, в пределе».
    [Test]
    public void A_farther_stop_set_by_hand_within_the_limit_stands()
    {
        Trade trade = Sol();
        trade.SetHandStop(230.50m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((230.50m, StopSource.Hand)));
    }

    // Spec «Стоп дальше предела»: the limit 3 % is 97, the stop stands at 95.
    [Test]
    public void A_stop_set_by_hand_beyond_the_limit_stands_as_typed_and_the_limit_is_kept()
    {
        Trade trade = Opened(TradeGenerator.Long(clickPrice: 100m, stop: 97m, stopSource: StopSource.Limit, lossLimit: 3m, target: null));
        trade.SetHandStop(95m, Tick);
        Assert.That((trade.Stop, trade.StopSource, trade.LossLimit, trade.IdeaStop), Is.EqualTo((95m, StopSource.Hand, (decimal?)3m, (decimal?)null)));
    }

    // Spec «Стоп в прибыли».
    [Test]
    public void A_stop_set_by_hand_on_the_side_of_the_profit_from_the_click_stands_as_it_is()
    {
        Trade trade = Sol();
        trade.SetHandStop(240.00m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((240.00m, StopSource.Hand)));
    }

    // Spec «Стоп шорта».
    [Test]
    public void A_stop_set_by_hand_of_a_short_stands_as_typed()
    {
        Trade trade = Opened(TradeGenerator.Long(side: TradeSide.Short, clickPrice: 1.4126m, stop: 1.4549m, stopSource: StopSource.Limit, lossLimit: 3m, target: null));
        trade.SetHandStop(1.4300m, 0.0001m);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((1.4300m, StopSource.Hand)));
    }

    // Spec «Идея не меняется»: the trade remembers the stop of the idea at the click.
    [Test]
    public void A_stop_set_by_hand_leaves_the_stop_of_the_idea_at_the_click()
    {
        Trade trade = Sol();
        trade.SetHandStop(233.00m, Tick);
        trade.SetHandStop(228.00m, Tick);
        Assert.That((trade.IdeaStop, trade.Stop), Is.EqualTo(((decimal?)231.38m, 228.00m)));
    }

    [Test]
    public void A_stop_set_by_hand_is_on_the_step_of_the_price()
    {
        Trade trade = Sol();
        trade.SetHandStop(233.005m, Tick);
        Assert.That((trade.Stop, trade.StopSource, trade.IdeaStop), Is.EqualTo((233.01m, StopSource.Hand, (decimal?)231.38m)));
    }

    [Test]
    public void The_same_stop_set_by_hand_changes_nothing()
    {
        Trade trade = Sol();
        trade.SetHandStop(233.00m, Tick);
        trade.StopMoved = false;
        Assert.Multiple(() =>
        {
            Assert.That(trade.SetHandStop(233.00m, Tick), Is.False);
            Assert.That(trade.StopMoved, Is.False);
        });
    }

    // Decision 2: the price is the same, the source is not.
    [Test]
    public void The_price_of_the_stop_of_the_idea_set_by_hand_makes_the_stop_one_by_hand()
    {
        Trade trade = Sol();
        Assert.Multiple(() =>
        {
            Assert.That(trade.SetHandStop(231.38m, Tick), Is.True);
            Assert.That((trade.Stop, trade.StopSource, trade.StopMoved), Is.EqualTo((231.38m, StopSource.Hand, true)));
        });
    }

    [Test]
    public void A_new_stop_forgets_the_last_refusal_of_the_exchange()
    {
        Trade trade = Sol();
        trade.StopRefusal = "Bybit: нет";
        trade.SetHandStop(233.00m, Tick);
        Assert.That(trade.StopRefusal, Is.Null);
    }

    [Test]
    public void A_stop_is_set_by_hand_only_while_the_trade_is_open()
    {
        Trade pending = TradeGenerator.Long(ideaStop: 231.38m, lossLimit: 3m);
        Trade closing = Sol();
        closing.StartClosing();
        Assert.Multiple(() =>
        {
            Assert.Throws<InvalidOperationException>(() => pending.SetHandStop(233m, Tick));
            Assert.Throws<InvalidOperationException>(() => closing.SetHandStop(233m, Tick));
            Assert.That((pending.Stop, pending.StopSource, closing.Stop, closing.StopSource), Is.EqualTo((231.38m, StopSource.Idea, 231.38m, StopSource.Idea)));
        });
    }

    // Spec «Стоп идеи ближе безубытка».
    [Test]
    public void A_stop_nearer_than_the_breakeven_is_the_one_in_force()
    {
        Trade trade = Hundred();
        trade.BreakevenStop = 100.1m;
        trade.BreakevenAt = TradeGenerator.Click.AddMinutes(5);
        trade.SetHandStop(105m, Tick);
        Assert.Multiple(() =>
        {
            Assert.That((trade.StopInForce, trade.ActiveStop, trade.StopSource), Is.EqualTo((true, 105m, StopSource.Hand)));
            Assert.That(FillKinds.Of(StopFill(105m), trade, []).Reason, Is.EqualTo(TradeCloseReason.Stop));
        });
    }

    // Spec «Стоп идеи дальше безубытка».
    [Test]
    public void A_stop_farther_than_the_breakeven_leaves_the_breakeven_in_force()
    {
        Trade trade = Sol();
        trade.BreakevenStop = 237.68m;
        trade.BreakevenAt = TradeGenerator.Click.AddMinutes(5);
        trade.SetHandStop(236.00m, Tick);
        Assert.Multiple(() =>
        {
            Assert.That((trade.StopInForce, trade.ActiveStop, trade.Stop), Is.EqualTo((false, 237.68m, 236.00m)));
            Assert.That(FillKinds.Of(StopFill(237.68m), trade, []).Reason, Is.EqualTo(TradeCloseReason.Breakeven));
        });
    }

    // Spec «Стоп руками дальше предела и безубыток».
    [Test]
    public void A_stop_set_by_hand_beyond_the_limit_leaves_the_breakeven_in_force()
    {
        Trade trade = Opened(TradeGenerator.Long(clickPrice: 100m, stop: 97m, stopSource: StopSource.Limit, lossLimit: 3m, target: null));
        trade.SetHandStop(95m, Tick);
        trade.BreakevenStop = 100.1m;
        Assert.That((trade.StopInForce, trade.ActiveStop, trade.Stop, trade.StopSource), Is.EqualTo((false, 100.1m, 95m, StopSource.Hand)));
    }

    [Test]
    public void For_a_short_the_lower_of_the_stop_and_the_breakeven_is_in_force()
    {
        Trade trade = Opened(TradeGenerator.Long(side: TradeSide.Short, clickPrice: 100m, stop: 103m, stopSource: StopSource.Limit, lossLimit: 3m, target: null));
        trade.BreakevenStop = 99.9m;
        Assert.That(trade.ActiveStop, Is.EqualTo(99.9m));
        trade.SetHandStop(95m, Tick);
        Assert.That(trade.ActiveStop, Is.EqualTo(95m));
    }

    // Change edit-trade-stop-and-plan, task 4.1 (design.md, decision 6).
    [Test]
    public void A_new_plan_keeps_the_trigger_of_the_breakeven_and_sends_a_changed_trailing_anew()
    {
        Trade trade = Opened(TradeGenerator.Long(plan: new ProfitPlan
        {
            BreakevenTrigger = 1m, Levels = [new ProfitLevel(2m, 50m)], TrailingTrigger = 3m, TrailingDistance = 1m
        }));
        trade.Trailing = TrailingState.Placed;
        trade.ChangePlan([new ProfitLevel(3m, 30m)], 1.5m, 0.7m);
        Assert.Multiple(() =>
        {
            Assert.That(trade.Plan.BreakevenTrigger, Is.EqualTo(1m));
            Assert.That(trade.Plan.Levels, Is.EqualTo(new[] { new ProfitLevel(3m, 30m) }));
            Assert.That((trade.Plan.TrailingTrigger, trade.Plan.TrailingDistance), Is.EqualTo(((decimal?)1.5m, (decimal?)0.7m)));
            Assert.That(trade.Trailing, Is.EqualTo(TrailingState.None));
        });
    }

    [Test]
    public void The_same_trailing_keeps_its_state_and_a_removed_one_held_by_the_exchange_is_cleared()
    {
        Trade trade = Opened(TradeGenerator.Long(plan: new ProfitPlan { TrailingTrigger = 3m, TrailingDistance = 1m }));
        trade.Trailing = TrailingState.Placed;
        trade.ChangePlan([new ProfitLevel(2m, 50m)], 3m, 1m);
        Assert.That(trade.Trailing, Is.EqualTo(TrailingState.Placed));
        trade.ChangePlan([], null, null);
        Assert.That((trade.Trailing, trade.Plan.Trailing), Is.EqualTo((TrailingState.Clearing, false)));
    }

    [Test]
    public void A_removed_trailing_the_exchange_refused_is_simply_gone()
    {
        Trade trade = Opened(TradeGenerator.Long(plan: new ProfitPlan { TrailingTrigger = 3m, TrailingDistance = 1m }));
        trade.Trailing = TrailingState.Refused;
        trade.TrailingRefusal = "Bybit: нет";
        trade.ChangePlan([], null, null);
        Assert.That((trade.Trailing, trade.TrailingRefusal), Is.EqualTo((TrailingState.None, (string?)null)));
    }

    [Test]
    public void The_plan_changes_only_while_the_trade_is_open()
    {
        Trade pending = TradeGenerator.Long();
        Assert.Throws<InvalidOperationException>(() => pending.ChangePlan([], null, null));
    }

    // SOLUSDT: click 237.40, the stop of the idea 231.38, the limit 3 % — 230.28.
    private static Trade Sol()
    {
        return Opened(TradeGenerator.Long(ideaStop: 231.38m, lossLimit: 3m));
    }

    private static Trade Hundred()
    {
        return Opened(TradeGenerator.Long(clickPrice: 100m, stop: 90m, stopSource: StopSource.Limit, ideaStop: 85m, lossLimit: 10m, target: null));
    }

    private static Trade Opened(Trade trade)
    {
        trade.Apply([new TradeFill("e1", trade.Id, trade.Side, trade.ClickPrice, trade.Quantity, 0m, FillKind.Entry, null, TradeGenerator.Click.AddSeconds(1))]);
        return trade;
    }

    private static ExchangeFill StopFill(decimal price)
    {
        return new ExchangeFill("x", "SOLUSDT", null, TradeSide.Short, price, 0.4m, 0.05m, ExchangeFillType.Trade, ExchangeStopType.StopLoss, TradeGenerator.Click.AddMinutes(30));
    }
}
