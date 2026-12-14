using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Unit.Domain.Services.Trades;

/// <summary>
///     Change take-idea-trades, task 3.1: the states of a trade and its moves (design.md, decisions 10 and 12; spec idea-trades
///     «Состояния сделки»).
/// </summary>
public sealed partial class TradeTests
{
    private static readonly DateTimeOffset At = TradeGenerator.Click;

    // Spec «Обычный путь».
    [Test]
    public void An_entry_filled_then_the_target_goes_pending_open_closed_by_the_target()
    {
        Trade trade = TradeGenerator.Long();
        Assert.That(trade.State, Is.EqualTo(TradeState.Pending));
        TradeFill entry = Fill("e1", TradeSide.Long, 237.40m, FillKind.Entry, null, 1);
        trade.Apply([entry]);
        Assert.That((trade.State, trade.OpenedAt), Is.EqualTo((TradeState.Open, (DateTimeOffset?)At.AddSeconds(1))));
        trade.Apply([entry, Fill("x1", TradeSide.Short, 245.54m, FillKind.Exit, TradeCloseReason.Target, 60)]);
        Assert.Multiple(() =>
        {
            Assert.That(trade.State, Is.EqualTo(TradeState.Closed));
            Assert.That(trade.CloseReason, Is.EqualTo(TradeCloseReason.Target));
            Assert.That(trade.ClosedAt, Is.EqualTo(At.AddSeconds(60)));
            Assert.That(trade.Result, Is.EqualTo(3.256m));
        });
    }

    // Spec «Вход не состоялся».
    [Test]
    public void An_entry_refused_by_Bybit_cancels_the_trade_with_its_reason()
    {
        Trade trade = TradeGenerator.Long();
        trade.Cancel("Bybit: ab not enough for new order", At);
        Assert.That((trade.State, trade.Reason, trade.Result), Is.EqualTo((TradeState.Cancelled, "Bybit: ab not enough for new order", (decimal?)null)));
    }

    [Test]
    public void A_move_the_table_does_not_have_throws()
    {
        Trade trade = TradeGenerator.Long();
        Assert.Throws<InvalidOperationException>(trade.StartClosing);
        trade.Cancel("нет", At);
        Assert.Throws<InvalidOperationException>(() => trade.Fail("нет"));
        Assert.Throws<InvalidOperationException>(() => trade.Close(TradeCloseReason.Manual, At, 0m));
    }

    [Test]
    public void A_refused_close_leaves_the_trade_open_with_the_reason()
    {
        Trade trade = Opened();
        trade.StartClosing();
        trade.CloseRefused("Bybit: reduce-only order has same side with current position");
        Assert.That((trade.State, trade.Reason), Is.EqualTo((TradeState.Open, "Bybit: reduce-only order has same side with current position")));
        trade.StartClosing();
        Assert.That(trade.State, Is.EqualTo(TradeState.Closing));
    }

    [Test]
    public void A_fill_that_makes_the_position_bigger_puts_the_trade_in_error()
    {
        Trade trade = Opened();
        trade.Apply([Fill("e1", TradeSide.Long, 237.40m, FillKind.Entry, null, 1), Fill("i1", TradeSide.Long, 238m, FillKind.Increase, null, 30)]);
        Assert.That(trade.State, Is.EqualTo(TradeState.Error));
    }

    [Test]
    public void A_trade_in_error_takes_its_numbers_and_does_not_move_by_them()
    {
        Trade trade = Opened();
        trade.Fail("позиция другой стороны");
        trade.Apply([Fill("e1", TradeSide.Long, 237.40m, FillKind.Entry, null, 1), Fill("x1", TradeSide.Short, 240m, FillKind.Exit, TradeCloseReason.Exchange, 30)]);
        Assert.That((trade.State, trade.Numbers.Held), Is.EqualTo((TradeState.Error, 0m)));
        trade.Close(TradeCloseReason.Exchange, At.AddMinutes(5), trade.Numbers.Result);
        Assert.That((trade.State, trade.CloseReason), Is.EqualTo((TradeState.Closed, (TradeCloseReason?)TradeCloseReason.Exchange)));
    }

    [Test]
    public void A_part_closed_leaves_the_trade_open()
    {
        Trade trade = Opened();
        trade.Apply([Fill("e1", TradeSide.Long, 237.40m, FillKind.Entry, null, 1), Fill("x1", TradeSide.Short, 240m, FillKind.Exit, TradeCloseReason.Exchange, 30, 0.2m)]);
        Assert.That((trade.State, trade.Numbers.Held), Is.EqualTo((TradeState.Open, 0.2m)));
    }

    [Test]
    public void The_states_that_hold_the_pair_are_pending_open_closing_and_error()
    {
        Assert.That(
            Enum.GetValues<TradeState>().Where(Trade.IsHolding),
            Is.EqualTo(new[] { TradeState.Pending, TradeState.Open, TradeState.Closing, TradeState.Error }));
    }

    // Change add-profit-protection, task 4.1: spec trade-profit-protection «Рубеж исполнен».
    [Test]
    public void A_fill_of_a_level_makes_the_trade_smaller_and_goes_to_its_outcome()
    {
        Trade trade = Opened();
        trade.Apply([Fill("e1", TradeSide.Long, 100m, FillKind.Entry, null, 1), Fill("m1", TradeSide.Short, 100.50m, FillKind.Exit, TradeCloseReason.Milestone, 30, 0.1m, fee: 0.0201m)]);
        Assert.Multiple(() =>
        {
            Assert.That((trade.State, trade.Numbers.Held), Is.EqualTo((TradeState.Open, 0.3m)));
            Assert.That(trade.Numbers.Result, Is.EqualTo(0.1m * 0.50m - 0.0201m));
        });
    }

    // Spec «Два рубежа по половине»: the last level sells the rest.
    [Test]
    public void The_fill_of_the_last_level_closes_the_trade_by_the_level()
    {
        Trade trade = Opened();
        trade.Apply([
            Fill("e1", TradeSide.Long, 100m, FillKind.Entry, null, 1),
            Fill("m1", TradeSide.Short, 100.50m, FillKind.Exit, TradeCloseReason.Milestone, 30, 0.2m),
            Fill("m2", TradeSide.Short, 101m, FillKind.Exit, TradeCloseReason.Milestone, 60, 0.2m)
        ]);
        Assert.That((trade.State, trade.CloseReason, trade.Result), Is.EqualTo((TradeState.Closed, (TradeCloseReason?)TradeCloseReason.Milestone, (decimal?)0.3m)));
    }

    // Design.md, decision 4: the stop in force is the breakeven once it is set, the first stop stays.
    [Test]
    public void The_stop_in_force_is_the_breakeven_once_set()
    {
        Trade trade = TradeGenerator.Long(plan: new ProfitPlan { BreakevenTrigger = 0.3m });
        Assert.That(trade.ActiveStop, Is.EqualTo(231.38m));
        trade.BreakevenStop = 237.67m;
        Assert.That((trade.ActiveStop, trade.Stop, trade.StopSource), Is.EqualTo((237.67m, 231.38m, StopSource.Idea)));
    }

    [Test]
    public void A_trade_has_no_plan_breakeven_or_trailing_unless_given()
    {
        Trade trade = TradeGenerator.Long();
        Assert.That((trade.Plan, trade.BreakevenStop, trade.BreakevenAt, trade.Trailing, trade.TrailingRefusal), Is.EqualTo((ProfitPlan.None, (decimal?)null, (DateTimeOffset?)null, TrailingState.None, (string?)null)));
    }

    [Test]
    public void The_new_reasons_and_the_purpose_of_a_level_have_their_words()
    {
        Assert.Multiple(() =>
        {
            Assert.That(new[] { TradeCloseReason.Breakeven, TradeCloseReason.Trailing, TradeCloseReason.Milestone }.Select(TradeNames.Of), Is.EqualTo(new[] { "breakeven", "trailing", "milestone" }));
            Assert.That(Enum.GetValues<TradeCloseReason>().Select(reason => TradeNames.Reason(TradeNames.Of(reason))), Is.EqualTo(Enum.GetValues<TradeCloseReason>().Cast<TradeCloseReason?>()));
            Assert.That(Enum.GetValues<TradeOrderPurpose>().Select(purpose => TradeNames.Purpose(TradeNames.Of(purpose))), Is.EqualTo(Enum.GetValues<TradeOrderPurpose>()));
            Assert.That(TradeNames.Of(TradeOrderPurpose.Milestone), Is.EqualTo("milestone"));
            Assert.That(Enum.GetValues<TrailingState>().Select(state => TradeNames.Trailing(TradeNames.Of(state))), Is.EqualTo(Enum.GetValues<TrailingState>()));
        });
    }

    [Test]
    public void An_order_of_a_level_keeps_its_price_and_its_number_and_others_have_none()
    {
        Trade trade = TradeGenerator.Long();
        TradeOrder level = TradeGenerator.Milestone(trade, 2, 1, 239.77m, 0.2m);
        Assert.That((level.Purpose, level.Price, level.Level, level.LinkId), Is.EqualTo((TradeOrderPurpose.Milestone, (decimal?)239.77m, (int?)1, TradeOrderId.Format(trade.Id, 2))));
        TradeOrder entry = TradeGenerator.Order(trade, 1, TradeOrderPurpose.Entry);
        Assert.That((entry.Price, entry.Level), Is.EqualTo(((decimal?)null, (int?)null)));
    }

    // Change add-trade-window, task 2.1: the end of a trade moves (design.md, decision 1; spec idea-trades «Смена срока сделки»).
    [Test]
    public void An_open_trade_takes_an_end_later_and_earlier_than_the_end_of_its_idea()
    {
        Trade trade = Opened();
        DateTimeOffset idea = trade.Until!.Value;
        DateTimeOffset now = At.AddMinutes(30);
        Assert.Multiple(() =>
        {
            Assert.That(trade.IdeaUntil, Is.EqualTo(idea));
            Assert.That(trade.MoveEnd(idea.AddHours(2), now), Is.True);
            Assert.That((trade.Until, trade.IdeaUntil), Is.EqualTo((idea.AddHours(2), idea)));
            Assert.That(trade.MoveEnd(idea.AddMinutes(-15), now), Is.True);
            Assert.That((trade.Until, trade.IdeaUntil), Is.EqualTo((idea.AddMinutes(-15), idea)));
            Assert.That(trade.MoveEnd(idea.AddDays(1).AddHours(18), now), Is.True);
            Assert.That(trade.Until, Is.EqualTo(idea.AddDays(1).AddHours(18)));
        });
    }

    [Test]
    public void An_end_nearer_than_a_minute_or_past_is_not_taken_and_the_end_stays()
    {
        Trade trade = Opened();
        DateTimeOffset before = trade.Until!.Value;
        DateTimeOffset now = At.AddMinutes(30);
        Assert.Multiple(() =>
        {
            Assert.That(trade.MoveEnd(now.AddSeconds(30), now), Is.False);
            Assert.That(trade.MoveEnd(now.AddSeconds(59), now), Is.False);
            Assert.That(trade.MoveEnd(now.AddMinutes(-30), now), Is.False);
            Assert.That(trade.Until, Is.EqualTo(before));
            Assert.That(Trade.EndMargin, Is.EqualTo(TimeSpan.FromMinutes(1)));
            Assert.That(trade.MoveEnd(now.Add(Trade.EndMargin), now), Is.True);
            Assert.That(trade.Until, Is.EqualTo(now.AddMinutes(1)));
        });
    }

    [Test]
    public void The_end_moves_only_while_the_trade_is_open()
    {
        DateTimeOffset now = At.AddMinutes(30);
        DateTimeOffset later = At.AddHours(5);
        Trade pending = TradeGenerator.Long();
        Trade closing = Opened();
        closing.StartClosing();
        Trade error = Opened();
        error.Fail("позиция другой стороны");
        Trade closed = Opened();
        closed.Close(TradeCloseReason.Target, now, 3m);
        Trade cancelled = TradeGenerator.Long();
        cancelled.Cancel("вход не ушёл вовремя", now);
        Assert.Multiple(() =>
        {
            foreach (Trade trade in new[] { pending, closing, error, closed, cancelled })
            {
                DateTimeOffset before = trade.Until!.Value;
                Assert.Throws<InvalidOperationException>(() => trade.MoveEnd(later, now), trade.State.ToString());
                Assert.That(trade.Until, Is.EqualTo(before), trade.State.ToString());
            }
        });
    }

    [Test]
    public void A_moved_end_is_cut_to_a_whole_second()
    {
        Trade trade = Opened();
        DateTimeOffset later = At.AddHours(5);
        Assert.That(trade.MoveEnd(later.AddMilliseconds(999).AddTicks(7), At), Is.True);
        Assert.That(trade.Until, Is.EqualTo(later));
    }

    // Change add-manual-trades, task 2.1 (design.md, decision 1): a trade by hand has no idea and may have no end.
    [Test]
    public void A_trade_by_hand_without_an_end_is_made_and_knows_no_idea()
    {
        Trade trade = TradeGenerator.Manual().Checked();
        Assert.Multiple(() =>
        {
            Assert.That(trade.Manual, Is.True);
            Assert.That((trade.IdeaId, trade.StrategyId, trade.Strategy, trade.Version), Is.EqualTo(((Guid?)null, (Guid?)null, (string?)null, (int?)null)));
            Assert.That((trade.Timeframe, trade.IdeaMoment, trade.IdeaUntil, trade.IdeaEntry), Is.EqualTo(((TimeSpan?)null, (DateTimeOffset?)null, (DateTimeOffset?)null, (decimal?)null)));
            Assert.That(trade.Until, Is.Null);
            Assert.That(TradeGenerator.Long().Checked().Manual, Is.False);
        });
    }

    [Test]
    public void A_trade_with_some_fields_of_an_idea_a_trade_by_hand_on_a_share_and_an_idea_without_an_end_throw()
    {
        Trade idea = TradeGenerator.Long();
        var some = new Trade
        {
            Id = Guid.NewGuid(),
            IdeaId = Guid.NewGuid(),
            Symbol = "SOLUSDT",
            Side = TradeSide.Long,
            AccountName = "Основной",
            Amount = 100m,
            Leverage = 3,
            ClickPrice = 238.42m,
            Quantity = 0.4m,
            Stop = 231.27m,
            StopSource = StopSource.Limit,
            EntryWait = TimeSpan.FromSeconds(30),
            StopAttempts = 3,
            CreatedAt = At
        };
        var share = new Trade
        {
            Id = Guid.NewGuid(),
            Symbol = "SBER",
            Exchange = Exchange.TInvest,
            Side = TradeSide.Long,
            AccountName = "Акции",
            Amount = 920m,
            Leverage = 1,
            ClickPrice = 306.70m,
            Quantity = 3m,
            Stop = 298m,
            StopSource = StopSource.Limit,
            EntryWait = TimeSpan.FromSeconds(30),
            StopAttempts = 3,
            CreatedAt = At
        };
        var endless = new Trade
        {
            Id = Guid.NewGuid(),
            IdeaId = idea.IdeaId,
            StrategyId = idea.StrategyId,
            Strategy = idea.Strategy,
            Version = idea.Version,
            Timeframe = idea.Timeframe,
            IdeaMoment = idea.IdeaMoment,
            IdeaUntil = idea.IdeaUntil,
            IdeaEntry = idea.IdeaEntry,
            Symbol = "SOLUSDT",
            Side = TradeSide.Long,
            AccountName = "Основной",
            Amount = 100m,
            Leverage = 3,
            ClickPrice = 238.42m,
            Quantity = 0.4m,
            Stop = 231.27m,
            StopSource = StopSource.Limit,
            EntryWait = TimeSpan.FromSeconds(30),
            StopAttempts = 3,
            CreatedAt = At
        };
        Assert.Multiple(() =>
        {
            Assert.Throws<InvalidOperationException>(() => some.Checked());
            Assert.Throws<InvalidOperationException>(() => share.Checked());
            Assert.Throws<InvalidOperationException>(() => endless.Checked());
            Assert.Throws<InvalidOperationException>(() => some.Restore(TradeState.Open, null, null, TradeResult.None, null, At, null));
        });
    }

    // Task 2.2; spec manual-trades «Задать срок».
    [Test]
    public void A_trade_by_hand_without_an_end_gets_one()
    {
        Trade trade = OpenedByHand();
        Assert.That(trade.MoveEnd(At.AddHours(22), At), Is.True);
        Assert.That(trade.Until, Is.EqualTo(At.AddHours(22)));
    }

    // Spec manual-trades «Убрать срок».
    [Test]
    public void The_end_of_a_trade_by_hand_is_taken_away()
    {
        Trade trade = OpenedByHand(until: At.AddHours(4));
        Assert.Multiple(() =>
        {
            Assert.That(trade.ClearEnd(), Is.True);
            Assert.That(trade.Until, Is.Null);
            Assert.That(trade.ClearEnd(), Is.False);
        });
    }

    // Spec manual-trades «Срок ближе минуты».
    [Test]
    public void An_end_nearer_than_a_minute_is_not_taken_by_a_trade_by_hand()
    {
        Trade trade = OpenedByHand();
        Assert.That(trade.MoveEnd(At.AddSeconds(30), At), Is.False);
        Assert.That(trade.Until, Is.Null);
    }

    [Test]
    public void The_end_of_a_trade_by_an_idea_or_of_one_not_open_is_not_taken_away()
    {
        Trade idea = Opened();
        Trade pending = TradeGenerator.Manual(until: At.AddHours(4));
        Assert.Multiple(() =>
        {
            Assert.Throws<InvalidOperationException>(() => idea.ClearEnd());
            Assert.Throws<InvalidOperationException>(() => pending.ClearEnd());
            Assert.That((idea.Until, pending.Until), Is.EqualTo(((DateTimeOffset?)At.AddHours(3), (DateTimeOffset?)At.AddHours(4))));
        });
    }

    private static Trade OpenedByHand(DateTimeOffset? until = null)
    {
        Trade trade = TradeGenerator.Manual(until: until);
        trade.Apply([Fill("e1", TradeSide.Long, 238.42m, FillKind.Entry, null, 1)]);
        return trade;
    }

    private static Trade Opened()
    {
        Trade trade = TradeGenerator.Long();
        trade.Apply([Fill("e1", TradeSide.Long, 237.40m, FillKind.Entry, null, 1)]);
        return trade;
    }

    // Change take-moex-idea-trades, fourth round of the review, finding 4: an entry ended short makes the trade of 2 lots of 3,
    // its amount by the same share; the trade never grows.
    [Test]
    public void An_entry_ended_short_shrinks_the_trade_and_its_amount_and_never_grows_it()
    {
        Trade trade = TradeGenerator.Share();
        trade.EndEntryAt(20m);

        Assert.Multiple(() =>
        {
            Assert.That((trade.Quantity, trade.Amount), Is.EqualTo((20m, 6134.00m)));
            Assert.That(() => trade.EndEntryAt(30m), Throws.InvalidOperationException);
            Assert.That(() => trade.EndEntryAt(0m), Throws.InvalidOperationException);
        });
    }

    private static TradeFill Fill(string id, TradeSide side, decimal price, FillKind kind, TradeCloseReason? reason, int seconds, decimal quantity = 0.4m, decimal fee = 0m)
    {
        return new TradeFill(id, Guid.Empty, side, price, quantity, fee, kind, reason, At.AddSeconds(seconds));
    }
}
