using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Unit.Domain.Services.Trades;

/// <summary>
///     Change add-trade-events, task 3.2 (design.md, decision 2): the feed of a trade by the scenarios of spec idea-trades
///     «Лента событий сделки», «Итоги ленты событий» and «Заявки без моментов».
/// </summary>
public sealed class TradeEventsTests
{
    private static readonly DateTimeOffset Click = new DateTimeOffset(2026, 12, 1, 12, 0, 41, TimeSpan.Zero);

    // Spec «Закрытая сделка с рубежом», «Итоги закрытой сделки».
    [Test]
    public void A_closed_trade_with_a_level_gives_its_events_in_order_and_its_totals()
    {
        Trade trade = Closed(TradeGenerator.Long(created: Click, leverage: 1), TradeCloseReason.Stop, At(5 * 3600));
        TradeOrder entry = Order(trade, 1, TradeOrderPurpose.Entry, TradeOrderStatus.Filled, 0, sent: 1, ended: 2);
        TradeOrder level = Order(trade, 2, TradeOrderPurpose.Milestone, TradeOrderStatus.Filled, 4 * 3600, sent: 4 * 3600 + 1, ended: 4 * 3600 + 60, level: 1, price: 241.10m, quantity: 0.2m);
        TradeFill[] fills =
        [
            Fill(trade, "e1", TradeSide.Long, 237.40m, 0.4m, 0.05m, FillKind.Entry, null, 2),
            Fill(trade, "f1", TradeSide.Long, 0m, 0m, 0.01m, FillKind.Funding, null, 4 * 3600 - 41),
            Fill(trade, "m1", TradeSide.Short, 241.10m, 0.2m, 0.03m, FillKind.Exit, TradeCloseReason.Milestone, 4 * 3600 + 60),
            Fill(trade, "s1", TradeSide.Short, 239.00m, 0.2m, 0.02m, FillKind.Exit, TradeCloseReason.Stop, 5 * 3600)
        ];

        TradeEventFeed feed = TradeEvents.Of(Book(trade, [entry, level], fills));

        Assert.That(feed.Events.Select(Label), Is.EqualTo(new[]
        {
            "click", "written 1", "accepted 1", "fill e1", "funding f1", "written 2", "accepted 2", "fill m1", "fill s1", "closed"
        }));
        TradeEvent click = feed.Events[0];
        Assert.Multiple(() =>
        {
            Assert.That((click.Amount, click.Leverage, click.Price), Is.EqualTo(((decimal?)100m, (int?)1, (decimal?)237.40m)));
            Assert.That(feed.Events.Single(row => row.Kind == TradeEventKind.Funding).Funding, Is.EqualTo(-0.01m));
            Assert.That(feed.Events[^1].CloseReason, Is.EqualTo(TradeCloseReason.Stop));
            Assert.That((feed.Fees, feed.Funding), Is.EqualTo((0.10m, -0.01m)));
            var result = TradeResult.Of(trade.Side, fills);
            Assert.That((feed.Fees, feed.Funding), Is.EqualTo((result.Fees, result.Funding)), "the totals of the feed are the numbers of the trade");
        });
    }

    // Spec «Вход исполнен частями».
    [Test]
    public void An_entry_filled_in_two_parts_gives_two_fills_and_one_take()
    {
        Trade trade = TradeGenerator.Long(created: Click);
        TradeOrder entry = Order(trade, 1, TradeOrderPurpose.Entry, TradeOrderStatus.Filled, 0, sent: 1, ended: 3);

        TradeEventFeed feed = TradeEvents.Of(Book(trade, [entry], [
            Fill(trade, "e1", TradeSide.Long, 237.40m, 0.3m, 0.04m, FillKind.Entry, null, 2),
            Fill(trade, "e2", TradeSide.Long, 237.45m, 0.1m, 0.01m, FillKind.Entry, null, 3)
        ]));

        Assert.That(feed.Events.Select(Label), Is.EqualTo(new[] { "click", "written 1", "accepted 1", "fill e1", "fill e2" }));
        Assert.That(feed.Events.Where(row => row.Kind == TradeEventKind.Fill).Select(row => (row.Fill!.Price, row.Fill.Quantity, row.Fill.Fee)),
            Is.EqualTo(new[] { (237.40m, 0.3m, 0.04m), (237.45m, 0.1m, 0.01m) }));
    }

    // Spec «Заявка отклонена».
    [Test]
    public void A_refused_order_of_a_level_stands_with_its_refusal_at_the_moment_of_the_refusal()
    {
        Trade trade = TradeGenerator.Long(created: Click);
        TradeOrder level = Order(trade, 4, TradeOrderPurpose.Milestone, TradeOrderStatus.Rejected, 60, ended: 61, level: 3, price: 241.10m, quantity: 0.2m, refusal: "доля больше остатка");

        TradeEventFeed feed = TradeEvents.Of(Book(trade, [level], []));

        Assert.That(feed.Events.Select(Label), Is.EqualTo(new[] { "click", "written 4", "rejected 4" }));
        TradeEvent refused = feed.Events[^1];
        Assert.That((refused.At, refused.Order!.Refusal), Is.EqualTo((At(61), "доля больше остатка")));
    }

    // Spec «Вход не состоялся».
    [Test]
    public void An_entry_the_emergency_stop_cancelled_before_its_send_gives_the_click_its_order_and_the_cancel_and_no_fees()
    {
        Trade trade = TradeGenerator.Long(created: Click);
        trade.Cancel("стоп-кран", At(3));
        TradeOrder entry = Order(trade, 1, TradeOrderPurpose.Entry, TradeOrderStatus.Cancelled, 0, ended: 3);

        TradeEventFeed feed = TradeEvents.Of(Book(trade, [entry], []));

        Assert.That(feed.Events.Select(Label), Is.EqualTo(new[] { "click", "written 1", "cancelled 1", "cancelled" }));
        Assert.That(feed.Events[^1].Reason, Is.EqualTo("стоп-кран"));
        Assert.That((feed.Fees, feed.Funding), Is.EqualTo((0m, 0m)));
    }

    // Spec «Ликвидация».
    [Test]
    public void A_liquidation_gives_its_fill_and_the_close_by_it()
    {
        Trade trade = Closed(TradeGenerator.Long(created: Click), TradeCloseReason.Liquidation, At(600));
        TradeOrder entry = Order(trade, 1, TradeOrderPurpose.Entry, TradeOrderStatus.Filled, 0, sent: 1, ended: 2);

        TradeEventFeed feed = TradeEvents.Of(Book(trade, [entry], [
            Fill(trade, "e1", TradeSide.Long, 237.40m, 0.4m, 0.05m, FillKind.Entry, null, 2),
            Fill(trade, "l1", TradeSide.Short, 160.20m, 0.4m, 0.04m, FillKind.Exit, TradeCloseReason.Liquidation, 600)
        ]));

        Assert.That(feed.Events.Select(Label).TakeLast(2), Is.EqualTo(new[] { "fill l1", "closed" }));
        Assert.That(feed.Events[^2].Fill!.Reason, Is.EqualTo(TradeCloseReason.Liquidation));
        Assert.That(feed.Events[^1].CloseReason, Is.EqualTo(TradeCloseReason.Liquidation));
    }

    // Spec «Заявка до изменения».
    [Test]
    public void An_order_written_before_the_moments_stands_once_at_its_write_with_its_state_now()
    {
        Trade trade = Closed(TradeGenerator.Long(created: Click), TradeCloseReason.Target, At(5 * 3600));
        TradeOrder entry = Order(trade, 1, TradeOrderPurpose.Entry, TradeOrderStatus.Filled, 0);
        TradeOrder refused = Order(trade, 2, TradeOrderPurpose.Milestone, TradeOrderStatus.Rejected, 5, level: 1, price: 241.10m, quantity: 0.2m, refusal: "доля больше остатка");
        TradeOrder cancelled = Order(trade, 3, TradeOrderPurpose.Milestone, TradeOrderStatus.Cancelled, 6, level: 2, price: 244.54m, quantity: 0.2m);

        TradeEventFeed feed = TradeEvents.Of(Book(trade, [entry, refused, cancelled], [
            Fill(trade, "e1", TradeSide.Long, 237.42m, 0.4m, 0.16m, FillKind.Entry, null, 1),
            Fill(trade, "t1", TradeSide.Short, 245.54m, 0.4m, 0.17m, FillKind.Exit, TradeCloseReason.Target, 5 * 3600 - 1)
        ]));

        Assert.That(feed.Events.Select(Label), Is.EqualTo(new[] { "click", "state 1", "fill e1", "state 2", "state 3", "fill t1", "closed" }));
        Assert.That(feed.Events.Where(row => row.Kind == TradeEventKind.OrderState).Select(row => (row.At, row.Order!.Status)),
            Is.EqualTo(new[] { (At(0), TradeOrderStatus.Filled), (At(5), TradeOrderStatus.Rejected), (At(6), TradeOrderStatus.Cancelled) }));
    }

    // Spec «Вход по снимку позиции».
    [Test]
    public void An_entry_from_the_snapshot_of_the_position_stands_marked_and_the_totals_are_the_numbers_of_the_trade()
    {
        Trade trade = TradeGenerator.Long(created: Click);
        var snapshot = new TradeFill(TradeResult.SnapshotId(trade.Id), trade.Id, TradeSide.Long, 237.42m, 0.4m, 0.16m, FillKind.Entry, null, At(1));
        TradeFill[] fills = [snapshot, Fill(trade, "f1", TradeSide.Long, 0m, 0m, -0.02m, FillKind.Funding, null, 3600)];

        TradeEventFeed feed = TradeEvents.Of(Book(trade, [Order(trade, 1, TradeOrderPurpose.Entry, TradeOrderStatus.Sent, 0, sent: 1)], fills));

        TradeEvent entry = feed.Events.Single(row => row.Kind == TradeEventKind.Fill);
        Assert.That((entry.Fill!.ExecId, entry.Snapshot), Is.EqualTo((snapshot.ExecId, true)));
        var result = TradeResult.Of(trade.Side, fills);
        Assert.That((feed.Fees, feed.Funding), Is.EqualTo((result.Fees, result.Funding)));
        Assert.That(feed.Funding, Is.EqualTo(0.02m), "funding received is above nought");
    }

    // A real fill of the entry takes the place of the snapshot in the feed as in the outcome.
    [Test]
    public void The_snapshot_gives_way_to_the_real_fills_of_the_entry_and_the_totals_follow_the_outcome()
    {
        Trade trade = TradeGenerator.Long(created: Click);
        TradeFill[] fills =
        [
            new TradeFill(TradeResult.SnapshotId(trade.Id), trade.Id, TradeSide.Long, 237.40m, 0.4m, 0m, FillKind.Entry, null, At(1)),
            Fill(trade, "e1", TradeSide.Long, 237.42m, 0.4m, 0.05m, FillKind.Entry, null, 2)
        ];

        TradeEventFeed feed = TradeEvents.Of(Book(trade, [], fills));

        Assert.That(feed.Events.Where(row => row.Kind == TradeEventKind.Fill).Select(row => (row.Fill!.ExecId, row.Snapshot)), Is.EqualTo(new[] { ("e1", false) }));
        var result = TradeResult.Of(trade.Side, fills);
        Assert.That((feed.Fees, feed.Funding), Is.EqualTo((result.Fees, result.Funding)));
    }

    // A filled order gives no row of its end: its fills show it.
    [Test]
    public void A_filled_order_gives_no_row_of_its_end()
    {
        Trade trade = TradeGenerator.Long(created: Click);
        TradeEventFeed feed = TradeEvents.Of(Book(trade, [Order(trade, 1, TradeOrderPurpose.Entry, TradeOrderStatus.Filled, 0, sent: 1, ended: 2)], []));

        Assert.That(feed.Events.Select(Label), Is.EqualTo(new[] { "click", "written 1", "accepted 1" }));
    }

    // An order written and not sent, without moments, gives only its write.
    [Test]
    public void A_pending_order_without_moments_gives_only_its_write()
    {
        Trade trade = TradeGenerator.Long(created: Click);
        TradeEventFeed feed = TradeEvents.Of(Book(trade, [Order(trade, 1, TradeOrderPurpose.Entry, TradeOrderStatus.Pending, 0)], []));

        Assert.That(feed.Events.Select(Label), Is.EqualTo(new[] { "click", "written 1" }));
    }

    // Review of the main session: the take is the moment the store learned of it, a fill the moment of Bybit — a market fill
    // usually comes a few milliseconds before the take of its own order. Within one second the stage decides; different
    // seconds keep the order of time, and the moments shown stay whole.
    [Test]
    public void Within_a_second_the_take_stands_before_the_fill_and_different_seconds_keep_their_order()
    {
        Trade trade = TradeGenerator.Long(created: Click);
        DateTimeOffset written = Click.AddMilliseconds(900);
        var entry = new TradeOrder(trade.Id, 1, TradeOrderPurpose.Entry, null, 0.4m, TradeOrderStatus.Filled, 1, written, null, null, written, null, null, false,
            null, Click.AddMilliseconds(1300), Click.AddMilliseconds(1300));
        DateTimeOffset levelWritten = Click.AddMilliseconds(1500);
        var level = new TradeOrder(trade.Id, 2, TradeOrderPurpose.Milestone, TradeCloseReason.Milestone, 0.2m, TradeOrderStatus.Sent, 1, levelWritten, null, null, levelWritten,
            241.10m, 1, false, null, Click.AddMilliseconds(1999));
        TradeFill[] fills =
        [
            new TradeFill("e1", trade.Id, TradeSide.Long, 237.40m, 0.4m, 0.05m, FillKind.Entry, null, Click.AddMilliseconds(1100)),
            new TradeFill("x1", trade.Id, TradeSide.Short, 241.10m, 0.2m, 0.03m, FillKind.Exit, TradeCloseReason.Milestone, Click.AddMilliseconds(2000))
        ];

        TradeEventFeed feed = TradeEvents.Of(Book(trade, [entry, level], fills));

        // Within the second 12:00:42 the stage decides: the write of the level stands before the take of the entry.
        Assert.That(feed.Events.Select(Label), Is.EqualTo(new[] { "click", "written 1", "written 2", "accepted 1", "accepted 2", "fill e1", "fill x1" }));
        Assert.That(feed.Events.Single(row => row.Kind == TradeEventKind.OrderAccepted && row.Order!.Number == 1).At, Is.EqualTo(Click.AddMilliseconds(1300)), "the moment shown is whole");
        Assert.That(feed.Events.Single(row => row.Kind == TradeEventKind.Fill && row.Fill!.ExecId == "e1").At, Is.EqualTo(Click.AddMilliseconds(1100)));
    }

    // The moments are written by different clocks: a take the database dated before the write of the bench stands after it.
    [Test]
    public void A_take_dated_before_the_write_stands_after_the_write()
    {
        Trade trade = TradeGenerator.Long(created: Click);
        TradeOrder entry = Order(trade, 2, TradeOrderPurpose.Close, TradeOrderStatus.Cancelled, 10, sent: 9, ended: 8, reason: TradeCloseReason.Manual);

        TradeEventFeed feed = TradeEvents.Of(Book(trade, [entry], []));

        Assert.That(feed.Events.Select(Label), Is.EqualTo(new[] { "click", "written 2", "accepted 2", "cancelled 2" }));
        Assert.That(feed.Events.Skip(1).Select(row => row.At), Is.EqualTo(new[] { At(10), At(10), At(10) }));
    }

    // «Ошибка» gives no row: the trade keeps no moment of it.
    [Test]
    public void A_trade_in_error_gives_no_row_of_the_error()
    {
        Trade trade = TradeGenerator.Long(created: Click);
        trade.Fail("позиция на бирже больше сделки");

        TradeEventFeed feed = TradeEvents.Of(Book(trade, [Order(trade, 1, TradeOrderPurpose.Entry, TradeOrderStatus.Filled, 0, sent: 1, ended: 2)], [
            Fill(trade, "e1", TradeSide.Long, 237.40m, 0.4m, 0.05m, FillKind.Entry, null, 2)
        ]));

        Assert.That(feed.Events.Select(Label), Is.EqualTo(new[] { "click", "written 1", "accepted 1", "fill e1" }));
    }

    private static string Label(TradeEvent row)
    {
        return row.Kind switch
        {
            TradeEventKind.Click => "click",
            TradeEventKind.OrderWritten => $"written {row.Order!.Number}",
            TradeEventKind.OrderAccepted => $"accepted {row.Order!.Number}",
            TradeEventKind.OrderRejected => $"rejected {row.Order!.Number}",
            TradeEventKind.OrderCancelled => $"cancelled {row.Order!.Number}",
            TradeEventKind.OrderState => $"state {row.Order!.Number}",
            TradeEventKind.Fill => $"fill {row.Fill!.ExecId}",
            TradeEventKind.Funding => $"funding {row.Fill!.ExecId}",
            TradeEventKind.Closed => "closed",
            TradeEventKind.Cancelled => "cancelled",
            _ => throw new ArgumentOutOfRangeException(nameof(row))
        };
    }

    private static DateTimeOffset At(int seconds)
    {
        return Click.AddSeconds(seconds);
    }

    private static Trade Closed(Trade trade, TradeCloseReason reason, DateTimeOffset at)
    {
        return trade.Restore(TradeState.Closed, null, reason, TradeResult.None, 0m, trade.CreatedAt.AddSeconds(2), at);
    }

    private static TradeBook Book(Trade trade, List<TradeOrder> orders, IEnumerable<TradeFill> fills)
    {
        return new TradeBook(trade, orders, [.. fills], new HashSet<string>());
    }

    private static TradeOrder Order(
        Trade trade,
        int number,
        TradeOrderPurpose purpose,
        TradeOrderStatus status,
        int created,
        int? sent = null,
        int? ended = null,
        int? level = null,
        decimal? price = null,
        decimal? quantity = null,
        string? refusal = null,
        TradeCloseReason? reason = null)
    {
        return new TradeOrder(
            trade.Id,
            number,
            purpose,
            reason ?? (purpose == TradeOrderPurpose.Milestone ? TradeCloseReason.Milestone : null),
            quantity ?? trade.Quantity,
            status,
            1,
            At(created),
            null,
            refusal,
            At(created),
            price,
            level,
            false,
            null,
            sent is { } s ? At(s) : null,
            ended is { } e ? At(e) : null);
    }

    private static TradeFill Fill(Trade trade, string id, TradeSide side, decimal price, decimal quantity, decimal fee, FillKind kind, TradeCloseReason? reason, int seconds)
    {
        return new TradeFill(id, trade.Id, side, price, quantity, fee, kind, reason, At(seconds));
    }
}
