using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Domain.Services.Trades;

/// <summary>
///     The feed of events of a trade (change add-trade-events, design.md, decision 2; spec idea-trades «Лента событий сделки»):
///     the click, the moments of its orders, its fills and payments of funding, and its close or cancel, by their moments. The
///     fills are the ones its outcome counts (<see cref="TradeResult.Counted" />). A filled order gives no row of its end — its
///     fills show it —, and an order without moments that is not written only gives one row of its state now at its write.
///     «Ошибка» gives no row: the trade keeps no moment of it. The rows go by the moment cut to its whole second, then by the
///     stage — the click, a write, a take, a fill, a refusal or a cancel, a payment, the close —, then by the number of the
///     order and the id of the fill: the take is the moment the store learned of it, a fill the moment of Bybit, and a market
///     fill usually comes a few milliseconds before the take of its own order (review of the main session). The moments shown
///     stay whole.
/// </summary>
public static class TradeEvents
{
    public static TradeEventFeed Of(TradeBook book)
    {
        Trade trade = book.Trade;
        List<(TradeEvent Event, int Stage, int Number, string ExecId)> rows =
        [
            (new TradeEvent(trade.CreatedAt, TradeEventKind.Click) { Amount = trade.Amount, Leverage = trade.Leverage, Price = trade.ClickPrice }, 0, 0, "")
        ];
        foreach (TradeOrder order in book.Orders)
        {
            rows.AddRange(Order(order).Select(row => (row.Event, row.Stage, order.Number, "")));
        }

        IReadOnlyList<TradeFill> fills = TradeResult.Counted(book.Fills);
        foreach (TradeFill fill in fills)
        {
            rows.Add(fill.Kind == FillKind.Funding
                ? (new TradeEvent(fill.Time, TradeEventKind.Funding) { Fill = fill, Funding = -fill.Fee }, 5, int.MaxValue, fill.ExecId)
                : (new TradeEvent(fill.Time, TradeEventKind.Fill) { Fill = fill, Snapshot = TradeResult.IsSnapshot(fill) }, 3, int.MaxValue, fill.ExecId));
        }

        if (trade.ClosedAt is { } closedAt && trade.State is TradeState.Closed)
        {
            rows.Add((new TradeEvent(closedAt, TradeEventKind.Closed) { CloseReason = trade.CloseReason }, 6, int.MaxValue, ""));
        }
        else if (trade.ClosedAt is { } cancelledAt && trade.State is TradeState.Cancelled)
        {
            rows.Add((new TradeEvent(cancelledAt, TradeEventKind.Cancelled) { Reason = trade.Reason }, 6, int.MaxValue, ""));
        }

        TradeEvent[] events =
        [
            .. rows.OrderBy(row => Second(row.Event.At))
                .ThenBy(row => row.Stage)
                .ThenBy(row => row.Number)
                .ThenBy(row => row.ExecId, StringComparer.Ordinal)
                .Select(row => row.Event)
        ];
        decimal fees = fills.Where(fill => fill.Kind != FillKind.Funding).Sum(fill => fill.Fee);
        decimal funding = -fills.Where(fill => fill.Kind == FillKind.Funding).Sum(fill => fill.Fee);
        return new TradeEventFeed(events, fees, funding);
    }

    // The rows of an order. The moments are written by several clocks — the bench at the write, the database at the take and
    // the end —, so the take and the end stand no earlier than the write, and the end no earlier than the take.
    private static IEnumerable<(TradeEvent Event, int Stage)> Order(TradeOrder order)
    {
        if (order.SentAt is null && order.EndedAt is null && order.Status != TradeOrderStatus.Pending)
        {
            yield return (new TradeEvent(order.CreatedAt, TradeEventKind.OrderState) { Order = order }, 1);
            yield break;
        }

        yield return (new TradeEvent(order.CreatedAt, TradeEventKind.OrderWritten) { Order = order }, 1);
        DateTimeOffset taken = order.CreatedAt;
        if (order.SentAt is { } sentAt)
        {
            taken = Later(sentAt, order.CreatedAt);
            yield return (new TradeEvent(taken, TradeEventKind.OrderAccepted) { Order = order }, 2);
        }

        if (order.EndedAt is { } endedAt && order.Status is TradeOrderStatus.Rejected or TradeOrderStatus.Cancelled)
        {
            TradeEventKind kind = order.Status == TradeOrderStatus.Rejected ? TradeEventKind.OrderRejected : TradeEventKind.OrderCancelled;
            yield return (new TradeEvent(Later(endedAt, taken), kind) { Order = order }, 4);
        }
    }

    // The moment cut to its whole second: the key of the order only, the moment shown stays whole.
    private static long Second(DateTimeOffset at)
    {
        return at.ToUnixTimeSeconds();
    }

    private static DateTimeOffset Later(DateTimeOffset one, DateTimeOffset other)
    {
        return one > other ? one : other;
    }
}
