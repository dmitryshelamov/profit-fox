namespace ProfitFox.Domain.ValueObjects.Trades.Enums;

/// <summary>
///     What an event of the feed of a trade is (change add-trade-events, design.md, decision 2): the entry by the click; an
///     order written, taken by the exchange, refused, cancelled, or — for an order written before the store kept its moments
///     — its state now at its write; a fill; a payment of funding; the close or the cancel of the trade.
/// </summary>
public enum TradeEventKind
{
    Click,
    OrderWritten,
    OrderAccepted,
    OrderRejected,
    OrderCancelled,
    OrderState,
    Fill,
    Funding,
    Closed,
    Cancelled
}
