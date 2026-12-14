using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Services.Trades;

namespace ProfitFox.Domain.Entities.Trades;

/// <summary>
///     An order of the bench (design.md, decision 4): written before it is sent, with the number that makes its link id at the
///     exchange, so a repeat of the send carries the same one; its purpose and, for a close, the reason; its quantity; where it
///     is; how many sends were tried and when the next may go; the id the exchange gave it; and why the exchange refused it.
///     An order of a level of the plan (change add-profit-protection, design.md, decision 5) has its price — a limit order —
///     and the number of its level; any other has neither: a market order. An order of a level the owner took out of the plan
///     is marked to be cancelled at the exchange (change edit-trade-stop-and-plan, design.md, decision 6). When the exchange
///     took it and when it ended — filled, refused or cancelled — the store writes in the write that changes its state, never
///     over the first one; the domain does not set them, and an order written before the change has neither (change
///     add-trade-events, design.md, decision 1). An add to the position (change add-to-trade, design.md, decisions 1 and 4)
///     has the sum the owner gave and the price at his click, the quantity its fills hold with their mean price as its price,
///     and whether the trade has counted its stop and plan anew after its fills; every other order has neither sum nor price
///     of the click and nothing to settle.
/// </summary>
public sealed record TradeOrder(
    Guid TradeId,
    int Number,
    TradeOrderPurpose Purpose,
    TradeCloseReason? Reason,
    decimal Quantity,
    TradeOrderStatus Status,
    int Attempts,
    DateTimeOffset NextAttemptAt,
    string? ExchangeOrderId,
    string? Refusal,
    DateTimeOffset CreatedAt,
    decimal? Price = null,
    int? Level = null,
    bool CancelRequested = false,
    Guid? RequestId = null,
    DateTimeOffset? SentAt = null,
    DateTimeOffset? EndedAt = null,
    decimal? Amount = null,
    decimal? ClickPrice = null,
    bool AddSettled = true,
    decimal? Filled = null)
{
    /// <summary>
    ///     Whether the order is an add to the position (change add-to-trade, design.md, decision 1) that has not ended yet: no
    ///     second add of the trade is taken while one waits.
    /// </summary>
    public bool AddWaiting => Purpose == TradeOrderPurpose.Add && Status is TradeOrderStatus.Pending or TradeOrderStatus.Sent;

    /// <summary>
    ///     The part of the sum of an add its fills do not hold (review of the main session): all of it before any fill, nought
    ///     for any other order.
    /// </summary>
    public decimal AddUnfilledAmount => Purpose == TradeOrderPurpose.Add && Amount is { } amount && Quantity > 0
        ? amount * Math.Max(0m, Quantity - (Filled ?? 0m)) / Quantity
        : 0m;

    /// <summary>
    ///     The <c>orderLinkId</c> of the order at Bybit.
    /// </summary>
    public string LinkId => TradeOrderId.Format(TradeId, Number);

    /// <summary>
    ///     Whether the order may move to <paramref name="status" />: only forward, and an end is final.
    /// </summary>
    public bool CanMoveTo(TradeOrderStatus status)
    {
        return Status switch
        {
            TradeOrderStatus.Pending => status != TradeOrderStatus.Pending,
            TradeOrderStatus.Sent => status is TradeOrderStatus.Filled or TradeOrderStatus.Rejected or TradeOrderStatus.Cancelled,
            _ => false
        };
    }
}
