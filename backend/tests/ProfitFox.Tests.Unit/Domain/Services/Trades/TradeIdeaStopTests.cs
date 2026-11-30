using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Unit.Domain.Services.Trades;

/// <summary>
///     Change edit-trade-stop-and-plan, tasks 2.1 and 2.2: the owner sets the stop of the idea of one open trade, its stop is
///     the nearer of it and the limit of the loss, and the stop in force is the nearer of the stop of the trade and the
///     breakeven (design.md, decisions 2 and 3; spec trade-risk «Стоп идеи сделки», trade-profit-protection «Стоп идеи сделки
///     и безубыток»).
/// </summary>
public sealed class TradeIdeaStopTests
{
    private const decimal Tick = 0.01m;

    // Spec «Стоп ближе».
    [Test]
    public void A_nearer_stop_of_the_idea_is_the_stop_of_the_trade_and_goes_to_the_exchange()
    {
        Trade trade = Sol();
        Assert.Multiple(() =>
        {
            Assert.That(trade.ChangeIdeaStop(233.00m, 3m, Tick), Is.True);
            Assert.That((trade.Stop, trade.StopSource, trade.IdeaStop), Is.EqualTo((233.00m, StopSource.Idea, (decimal?)233.00m)));
            Assert.That(trade.StopMoved, Is.True);
        });
    }

    // Spec «Стоп дальше, в пределе».
    [Test]
    public void A_farther_stop_of_the_idea_within_the_limit_stands()
    {
        Trade trade = Sol();
        trade.ChangeIdeaStop(230.50m, 3m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((230.50m, StopSource.Idea)));
    }

    // Spec «Стоп дальше предела».
    [Test]
    public void A_stop_of_the_idea_beyond_the_limit_stands_at_the_limit_and_is_kept()
    {
        Trade trade = Sol();
        trade.ChangeIdeaStop(228.00m, 3m, Tick);
        Assert.That((trade.Stop, trade.StopSource, trade.IdeaStop), Is.EqualTo((230.28m, StopSource.Limit, (decimal?)228.00m)));
    }

    // Spec «Стоп в прибыли».
    [Test]
    public void A_stop_of_the_idea_on_the_side_of_the_profit_from_the_click_stands_as_it_is()
    {
        Trade trade = Sol();
        trade.ChangeIdeaStop(240.00m, 3m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((240.00m, StopSource.Idea)));
    }

    // Spec «Стоп шорта».
    [Test]
    public void The_stop_of_the_idea_of_a_short_is_above_the_price_of_the_click()
    {
        Trade trade = Opened(TradeGenerator.Long(side: TradeSide.Short, clickPrice: 1.4126m, stop: 1.4549m, stopSource: StopSource.Limit, lossLimit: 3m, target: null));
        trade.ChangeIdeaStop(1.4300m, 3m, 0.0001m);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((1.4300m, StopSource.Idea)));
    }

    // Spec «Предел сменили в настройках».
    [Test]
    public void The_stop_of_the_idea_of_the_trade_stays_with_it_when_the_limit_changes()
    {
        Trade trade = Hundred();
        trade.ChangeIdeaStop(95m, 10m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((95m, StopSource.Idea)));
        trade.Recount(3m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((97m, StopSource.Limit)));
        trade.Recount(20m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((95m, StopSource.Idea)));
    }

    // Spec «Предел расширили после стопа на пределе».
    [Test]
    public void A_wider_limit_takes_the_stop_to_the_price_the_owner_typed()
    {
        Trade trade = Hundred();
        trade.ChangeIdeaStop(88m, 10m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((90m, StopSource.Limit)));
        trade.Recount(20m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((88m, StopSource.Idea)));
    }

    [Test]
    public void Without_a_limit_the_stop_is_the_stop_of_the_idea_on_the_step_of_the_price()
    {
        Trade trade = Sol();
        trade.ChangeIdeaStop(233.004m, null, Tick);
        Assert.That((trade.Stop, trade.StopSource, trade.IdeaStop), Is.EqualTo((233.00m, StopSource.Idea, (decimal?)233.00m)));
    }

    [Test]
    public void The_same_stop_of_the_idea_changes_nothing()
    {
        Trade trade = Sol();
        trade.ChangeIdeaStop(233.00m, 3m, Tick);
        trade.StopMoved = false;
        Assert.Multiple(() =>
        {
            Assert.That(trade.ChangeIdeaStop(233.00m, 3m, Tick), Is.False);
            Assert.That(trade.StopMoved, Is.False);
        });
    }

    [Test]
    public void A_new_stop_forgets_the_last_refusal_of_the_exchange()
    {
        Trade trade = Sol();
        trade.StopRefusal = "Bybit: нет";
        trade.ChangeIdeaStop(233.00m, 3m, Tick);
        Assert.That(trade.StopRefusal, Is.Null);
    }

    [Test]
    public void The_stop_of_the_idea_changes_only_while_the_trade_is_open()
    {
        Trade pending = TradeGenerator.Long(ideaStop: 231.38m, lossLimit: 3m);
        Assert.Throws<InvalidOperationException>(() => pending.ChangeIdeaStop(233m, 3m, Tick));
    }

    // Spec «Стоп идеи ближе безубытка».
    [Test]
    public void A_stop_nearer_than_the_breakeven_is_the_one_in_force()
    {
        Trade trade = Hundred();
        trade.BreakevenStop = 100.1m;
        trade.BreakevenAt = TradeGenerator.Click.AddMinutes(5);
        trade.ChangeIdeaStop(105m, 10m, Tick);
        Assert.Multiple(() =>
        {
            Assert.That((trade.StopInForce, trade.ActiveStop), Is.EqualTo((true, 105m)));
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
        trade.ChangeIdeaStop(236.00m, 3m, Tick);
        Assert.Multiple(() =>
        {
            Assert.That((trade.StopInForce, trade.ActiveStop, trade.Stop), Is.EqualTo((false, 237.68m, 236.00m)));
            Assert.That(FillKinds.Of(StopFill(237.68m), trade, []).Reason, Is.EqualTo(TradeCloseReason.Breakeven));
        });
    }

    [Test]
    public void For_a_short_the_lower_of_the_stop_and_the_breakeven_is_in_force()
    {
        Trade trade = Opened(TradeGenerator.Long(side: TradeSide.Short, clickPrice: 100m, stop: 103m, stopSource: StopSource.Limit, lossLimit: 3m, target: null));
        trade.BreakevenStop = 99.9m;
        Assert.That(trade.ActiveStop, Is.EqualTo(99.9m));
        trade.ChangeIdeaStop(95m, 3m, Tick);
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
