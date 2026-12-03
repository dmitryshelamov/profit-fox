using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Unit.Domain.Services.Trades;

/// <summary>
///     Change apply-loss-limit-to-open-trades, tasks 2.1 and 2.2: a trade keeps the stop of its idea and the limit its stop was
///     counted by, and <see cref="Trade.Recount" /> counts its stop anew by another limit (design.md, decisions 1 and 2; spec
///     trade-risk «Смена предела потери у открытых сделок»).
/// </summary>
public sealed class TradeRecountTests
{
    private const decimal Tick = 0.01m;

    // Task 2.1: the trade as it is built at the click.
    [Test]
    public void A_trade_keeps_the_stop_of_its_idea_and_the_limit_of_its_stop_and_has_no_stop_to_send()
    {
        Trade trade = TradeGenerator.Long(ideaStop: 231.3812m, lossLimit: 10m);
        Assert.Multiple(() =>
        {
            Assert.That((trade.IdeaStop, trade.LossLimit), Is.EqualTo(((decimal?)231.3812m, (decimal?)10m)));
            Assert.That(trade.StopMoved, Is.False);
            Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((231.38m, StopSource.Idea)));
        });
    }

    [Test]
    public void A_trade_built_without_them_knows_neither()
    {
        Trade trade = TradeGenerator.Long();
        Assert.That((trade.IdeaStop, trade.LossLimit, trade.StopMoved), Is.EqualTo(((decimal?)null, (decimal?)null, false)));
    }

    // Spec «Предел сузили».
    [Test]
    public void A_narrower_limit_takes_the_stop_of_an_open_trade_to_the_new_limit_and_marks_it_to_send()
    {
        Trade trade = Opened(TradeSide.Long, ideaStop: 85m, stop: 90m, source: StopSource.Limit, lossLimit: 10m);
        Assert.Multiple(() =>
        {
            Assert.That(trade.Recount(3m, Tick), Is.True);
            Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((97m, StopSource.Limit)));
            Assert.That((trade.LossLimit, trade.StopMoved), Is.EqualTo(((decimal?)3m, true)));
        });
    }

    // Spec «Предел расширили до стопа идеи».
    [Test]
    public void A_wider_limit_takes_the_stop_back_to_the_stop_of_the_idea()
    {
        Trade trade = Opened(TradeSide.Short, ideaStop: 108m, stop: 103m, source: StopSource.Limit, lossLimit: 3m);
        Assert.Multiple(() =>
        {
            Assert.That(trade.Recount(10m, Tick), Is.True);
            Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((108m, StopSource.Idea)));
            Assert.That((trade.LossLimit, trade.StopMoved), Is.EqualTo(((decimal?)10m, true)));
        });
    }

    // Spec «Предел расширили у идеи без стопа».
    [Test]
    public void A_wider_limit_of_an_idea_without_a_stop_takes_the_stop_to_the_new_limit()
    {
        Trade trade = Opened(TradeSide.Long, ideaStop: null, stop: 97m, source: StopSource.Limit, lossLimit: 3m);
        trade.Recount(5m, Tick);
        Assert.That((trade.Stop, trade.StopSource, trade.StopMoved), Is.EqualTo((95m, StopSource.Limit, true)));
    }

    // Spec «Стоп идеи ближе обоих пределов».
    [Test]
    public void A_stop_of_the_idea_nearer_than_both_limits_stays_and_only_the_limit_is_kept()
    {
        Trade trade = Opened(TradeSide.Long, ideaStop: 98m, stop: 98m, source: StopSource.Idea, lossLimit: 10m);
        Assert.Multiple(() =>
        {
            Assert.That(trade.Recount(3m, Tick), Is.True);
            Assert.That((trade.Stop, trade.StopSource, trade.StopMoved), Is.EqualTo((98m, StopSource.Idea, false)));
            Assert.That(trade.LossLimit, Is.EqualTo(3m));
        });
    }

    [Test]
    public void The_same_limit_changes_nothing()
    {
        Trade trade = Opened(TradeSide.Long, ideaStop: 85m, stop: 97m, source: StopSource.Limit, lossLimit: 3m);
        Assert.That((trade.Recount(3m, Tick), trade.Stop, trade.StopMoved), Is.EqualTo((false, 97m, false)));
    }

    // Spec «Сделка ждёт входа»: the stop goes with the entry, so there is nothing to send.
    [Test]
    public void A_pending_trade_takes_the_new_stop_without_marking_it_to_send()
    {
        Trade trade = TradeGenerator.Long(clickPrice: 100m, stop: 90m, stopSource: StopSource.Limit, ideaStop: 85m, lossLimit: 10m);
        Assert.Multiple(() =>
        {
            Assert.That(trade.Recount(3m, Tick), Is.True);
            Assert.That((trade.State, trade.Stop, trade.StopSource), Is.EqualTo((TradeState.Pending, 97m, StopSource.Limit)));
            Assert.That(trade.StopMoved, Is.False);
        });
    }

    // Spec «Стоп в безубытке»: the trade keeps the new stop, the breakeven stays in force.
    [Test]
    public void A_trade_with_its_stop_at_the_breakeven_keeps_the_new_stop_and_the_breakeven_stays_in_force()
    {
        Trade trade = Opened(TradeSide.Long, ideaStop: 85m, stop: 90m, source: StopSource.Limit, lossLimit: 10m);
        trade.BreakevenStop = 100.30m;
        trade.BreakevenAt = TradeGenerator.Click.AddMinutes(5);
        trade.Recount(3m, Tick);
        Assert.That((trade.Stop, trade.ActiveStop), Is.EqualTo((97m, 100.30m)));
    }

    // Decision 2, step 1: the leverage of the trade may be above the leverage of the settings now.
    [Test]
    public void A_limit_beyond_half_the_way_to_the_liquidation_stops_a_step_short_of_it()
    {
        Trade trade = Opened(TradeSide.Long, ideaStop: null, stop: 97m, source: StopSource.Limit, lossLimit: 3m, leverage: 10);
        trade.Recount(8m, Tick);
        Assert.Multiple(() =>
        {
            Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((95.01m, StopSource.Limit)));
            Assert.That(trade.LossLimit, Is.EqualTo(8m));
            Assert.That(Math.Abs(trade.ClickPrice - trade.Stop) / trade.ClickPrice, Is.LessThan(1m / (2 * trade.Leverage)));
        });
    }

    [Test]
    public void A_stop_of_the_idea_beyond_half_the_way_to_the_liquidation_gives_way_to_it()
    {
        Trade trade = Opened(TradeSide.Short, ideaStop: 107m, stop: 103m, source: StopSource.Limit, lossLimit: 3m, leverage: 10);
        trade.Recount(10m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((104.99m, StopSource.Limit)));
    }

    // Spec «Сделка закрывается»; and in error or ended.
    [Test]
    public void A_trade_closing_in_error_or_closed_is_not_counted_anew()
    {
        Trade closing = Opened(TradeSide.Long, ideaStop: 85m, stop: 90m, source: StopSource.Limit, lossLimit: 10m);
        closing.StartClosing();
        Trade error = Opened(TradeSide.Long, ideaStop: 85m, stop: 90m, source: StopSource.Limit, lossLimit: 10m);
        error.Fail("позиция другой стороны");
        Trade closed = Opened(TradeSide.Long, ideaStop: 85m, stop: 90m, source: StopSource.Limit, lossLimit: 10m);
        closed.Close(TradeCloseReason.Manual, TradeGenerator.Click.AddHours(1), 0m);
        Trade cancelled = TradeGenerator.Long();
        cancelled.Cancel("нет", TradeGenerator.Click);
        Assert.Multiple(() =>
        {
            foreach (Trade trade in new[] { closing, error, closed, cancelled })
            {
                Assert.Throws<InvalidOperationException>(() => trade.Recount(3m, Tick));
                Assert.That(trade.Stop, Is.EqualTo(trade == cancelled ? 231.38m : 90m));
            }
        });
    }

    // Change hand-stop-over-loss-limit, task 2.3 (design.md, decision 3); spec «Стоп руками».
    [Test]
    public void A_stop_set_by_hand_is_not_counted_anew_and_only_the_limit_is_kept()
    {
        Trade trade = Opened(TradeSide.Long, ideaStop: null, stop: 97m, source: StopSource.Limit, lossLimit: 3m);
        trade.SetHandStop(95m, Tick);
        trade.StopMoved = false;
        Assert.Multiple(() =>
        {
            Assert.That(trade.StopBy(2m, Tick), Is.EqualTo((95m, StopSource.Hand)));
            Assert.That(trade.Recount(2m, Tick), Is.True);
            Assert.That((trade.Stop, trade.StopSource, trade.LossLimit, trade.StopMoved), Is.EqualTo((95m, StopSource.Hand, (decimal?)2m, false)));
            Assert.That(trade.Recount(2m, Tick), Is.False);
        });
    }

    // Spec trade-risk «Предел сменили в настройках».
    [Test]
    public void A_stop_set_by_hand_stays_with_the_trade_when_the_limit_changes()
    {
        Trade trade = Opened(TradeSide.Long, ideaStop: 85m, stop: 90m, source: StopSource.Limit, lossLimit: 10m);
        trade.SetHandStop(95m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((95m, StopSource.Hand)));
        trade.Recount(3m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((95m, StopSource.Hand)));
        trade.Recount(20m, Tick);
        Assert.That((trade.Stop, trade.StopSource, trade.IdeaStop), Is.EqualTo((95m, StopSource.Hand, (decimal?)85m)));
    }

    // Spec trade-risk «Предел расширили после стопа на пределе».
    [Test]
    public void A_stop_set_by_hand_beyond_the_limit_stands_before_and_after_a_wider_limit()
    {
        Trade trade = Opened(TradeSide.Long, ideaStop: 85m, stop: 90m, source: StopSource.Limit, lossLimit: 10m);
        trade.SetHandStop(88m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((88m, StopSource.Hand)));
        trade.Recount(20m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((88m, StopSource.Hand)));
    }

    // Change hand-stop-over-loss-limit, task 2.4 (design.md, decision 4); spec trade-risk «Вернули к пределу».
    [Test]
    public void A_stop_set_by_hand_goes_back_to_the_limit_nearer_than_the_stop_of_the_idea()
    {
        Trade trade = Opened(TradeSide.Long, ideaStop: 95m, stop: 97m, source: StopSource.Limit, lossLimit: 3m);
        trade.SetHandStop(93m, Tick);
        trade.StopMoved = false;
        trade.StopRefusal = "Bybit: нет";
        trade.DropHandStop(3m, Tick);
        Assert.Multiple(() =>
        {
            Assert.That((trade.Stop, trade.StopSource, trade.LossLimit), Is.EqualTo((97m, StopSource.Limit, (decimal?)3m)));
            Assert.That((trade.StopMoved, trade.StopRefusal), Is.EqualTo((true, (string?)null)));
        });
    }

    // Spec trade-risk «Вернули к стопу идеи».
    [Test]
    public void A_stop_set_by_hand_goes_back_to_the_stop_of_the_idea_nearer_than_the_limit()
    {
        Trade trade = Opened(TradeSide.Long, ideaStop: 98m, stop: 98m, source: StopSource.Idea, lossLimit: 3m);
        trade.SetHandStop(95m, Tick);
        trade.DropHandStop(3m, Tick);
        Assert.That((trade.Stop, trade.StopSource, trade.StopMoved), Is.EqualTo((98m, StopSource.Idea, true)));
    }

    // Spec trade-risk «Предел после возврата».
    [Test]
    public void A_stop_back_at_the_limit_is_counted_anew_by_the_next_limit()
    {
        Trade trade = Opened(TradeSide.Long, ideaStop: null, stop: 97m, source: StopSource.Limit, lossLimit: 3m);
        trade.SetHandStop(93m, Tick);
        trade.DropHandStop(3m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((97m, StopSource.Limit)));
        trade.Recount(2m, Tick);
        Assert.That((trade.Stop, trade.StopSource, trade.LossLimit), Is.EqualTo((98m, StopSource.Limit, (decimal?)2m)));
    }

    [Test]
    public void Without_a_limit_a_stop_set_by_hand_goes_back_to_the_stop_of_the_idea_on_the_step_of_the_price()
    {
        Trade trade = Opened(TradeSide.Long, ideaStop: 98.004m, stop: 98m, source: StopSource.Idea, lossLimit: 3m);
        trade.SetHandStop(95m, Tick);
        trade.DropHandStop(null, Tick);
        Assert.That((trade.Stop, trade.StopSource, trade.LossLimit), Is.EqualTo((98m, StopSource.Idea, (decimal?)3m)));
    }

    [Test]
    public void Without_a_limit_and_a_stop_of_the_idea_a_stop_set_by_hand_stays()
    {
        Trade trade = Opened(TradeSide.Long, ideaStop: null, stop: 97m, source: StopSource.Limit, lossLimit: 3m);
        trade.SetHandStop(95m, Tick);
        Assert.Throws<InvalidOperationException>(() => trade.DropHandStop(null, Tick));
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((95m, StopSource.Hand)));
    }

    [Test]
    public void Only_a_stop_set_by_hand_of_an_open_trade_goes_back()
    {
        Trade notByHand = Opened(TradeSide.Long, ideaStop: 85m, stop: 90m, source: StopSource.Limit, lossLimit: 10m);
        Trade closing = Opened(TradeSide.Long, ideaStop: 85m, stop: 90m, source: StopSource.Limit, lossLimit: 10m);
        closing.SetHandStop(95m, Tick);
        closing.StartClosing();
        Assert.Multiple(() =>
        {
            Assert.Throws<InvalidOperationException>(() => notByHand.DropHandStop(3m, Tick));
            Assert.Throws<InvalidOperationException>(() => closing.DropHandStop(3m, Tick));
            Assert.That((notByHand.Stop, notByHand.StopSource, closing.Stop, closing.StopSource), Is.EqualTo((90m, StopSource.Limit, 95m, StopSource.Hand)));
        });
    }

    // Change add-manual-trades, task 2.3; spec manual-trades «Стоп ближе предела».
    [Test]
    public void The_typed_stop_of_a_trade_by_hand_within_the_limit_is_its_stop()
    {
        Trade trade = TradeGenerator.Manual(typedStop: 233.00m, stop: 233.00m, stopSource: StopSource.Idea);
        trade.Recount(3m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((233.00m, StopSource.Idea)));
    }

    // Spec manual-trades «Стоп не введён».
    [Test]
    public void A_trade_by_hand_without_a_typed_stop_has_its_stop_at_the_limit()
    {
        Trade trade = TradeGenerator.Manual(stop: 200m);
        trade.Recount(3m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((231.27m, StopSource.Limit)));
    }

    // Spec manual-trades «Стоп дальше предела».
    [Test]
    public void A_typed_stop_beyond_the_limit_gives_way_to_the_limit()
    {
        Trade trade = TradeGenerator.Manual(side: TradeSide.Short, typedStop: 250.00m, stop: 250.00m, stopSource: StopSource.Idea);
        trade.Recount(3m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((245.57m, StopSource.Limit)));
    }

    // Spec manual-trades «Предел расширили до введённого стопа».
    [Test]
    public void A_wider_limit_takes_the_stop_of_a_trade_by_hand_back_to_its_typed_stop()
    {
        Trade trade = OpenedByHand(typedStop: 95m, stop: 97m, source: StopSource.Limit);
        Assert.That(trade.Recount(10m, Tick), Is.True);
        Assert.That((trade.Stop, trade.StopSource, trade.StopMoved), Is.EqualTo((95m, StopSource.Idea, true)));
    }

    // Spec manual-trades «Предел сузили».
    [Test]
    public void A_narrower_limit_takes_the_typed_stop_of_a_trade_by_hand_to_the_limit()
    {
        Trade trade = OpenedByHand(typedStop: 95m, stop: 95m, source: StopSource.Idea, lossLimit: 10m);
        trade.Recount(3m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((97m, StopSource.Limit)));
    }

    // Spec manual-trades «Стоп руками».
    [Test]
    public void A_stop_set_by_hand_of_a_trade_by_hand_is_not_counted_anew()
    {
        Trade trade = OpenedByHand(typedStop: null, stop: 97m, source: StopSource.Limit);
        trade.SetHandStop(96m, Tick);
        trade.Recount(2m, Tick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((96m, StopSource.Hand)));
    }

    [Test]
    public void A_stop_set_by_hand_of_a_trade_by_hand_without_a_typed_stop_goes_back_to_the_limit()
    {
        Trade trade = OpenedByHand(typedStop: null, stop: 97m, source: StopSource.Limit);
        trade.SetHandStop(93m, Tick);
        trade.DropHandStop(3m, Tick);
        Assert.Multiple(() =>
        {
            Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((97m, StopSource.Limit)));
            Assert.Throws<InvalidOperationException>(() =>
            {
                trade.SetHandStop(93m, Tick);
                trade.DropHandStop(null, Tick);
            });
        });
    }

    private static Trade OpenedByHand(decimal? typedStop, decimal stop, StopSource source, decimal lossLimit = 3m)
    {
        Trade trade = TradeGenerator.Manual(clickPrice: 100m, stop: stop, stopSource: source, typedStop: typedStop, lossLimit: lossLimit);
        trade.Apply([new TradeFill("e1", trade.Id, TradeSide.Long, 100m, trade.Quantity, 0m, FillKind.Entry, null, TradeGenerator.Click.AddSeconds(1))]);
        return trade;
    }

    private static Trade Opened(TradeSide side, decimal? ideaStop, decimal stop, StopSource source, decimal lossLimit, int leverage = 3)
    {
        Trade trade = TradeGenerator.Long(side: side, clickPrice: 100m, stop: stop, stopSource: source, ideaStop: ideaStop, lossLimit: lossLimit, leverage: leverage, target: null);
        trade.Apply([new TradeFill("e1", trade.Id, side, 100m, trade.Quantity, 0m, FillKind.Entry, null, TradeGenerator.Click.AddSeconds(1))]);
        return trade;
    }
}
