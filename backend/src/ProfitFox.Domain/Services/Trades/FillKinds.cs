using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Domain.Services.Trades;

/// <summary>
///     What a fill of the pair is to the trade that holds the pair, and the reason of a fill that makes the position smaller
///     (change take-idea-trades, design.md, decision 5), by the first rule that holds:
///     <list type="number">
///         <item>a fill of a liquidation is «ликвидирована», one of an auto-deleveraging «закрыта биржей (ADL)»;</item>
///         <item>a payment of funding is a payment: it goes to the outcome, not to the quantity;</item>
///         <item>a fill of an order of the bench of this trade is its entry — an add to the position too (change add-to-trade, design.md, decision 1) —, a sale of a level of its plan «по рубежу», or its close with the reason of the order;</item>
///         <item>a fill of the stop of the position is «в безубыток» once the move of the stop to the breakeven was taken, and
///         «по стопу» before; one of its trailing stop is «по трейлингу», one of its target «по цели» (change add-profit-protection, design.md, decisions 6 and 8);</item>
///         <item>any other fill is «на бирже» when it makes the position smaller, and is not the entry when it makes it bigger.</item>
///     </list>
/// </summary>
public static class FillKinds
{
    /// <param name="fill">The fill as the exchange told it.</param>
    /// <param name="trade">The trade that holds the pair.</param>
    /// <param name="orders">The orders of the trade.</param>
    public static (FillKind Kind, TradeCloseReason? Reason) Of(ExchangeFill fill, Trade trade, IReadOnlyCollection<TradeOrder> orders)
    {
        switch (fill.Type)
        {
            case ExchangeFillType.Liquidation:
                return (FillKind.Exit, TradeCloseReason.Liquidation);
            case ExchangeFillType.Adl:
                return (FillKind.Exit, TradeCloseReason.Adl);
            case ExchangeFillType.Funding:
                return (FillKind.Funding, null);
            case ExchangeFillType.MarginCall:
                // The forced close of the broker goes first, whoever sent the order (change take-moex-idea-trades, design.md,
                // decision 7).
                return (FillKind.Exit, TradeCloseReason.MarginCall);
        }

        if (TradeOrderId.Parse(fill.OrderLinkId) is { } link && link.TradeId == trade.Id
                                                            && orders.FirstOrDefault(order => order.Number == link.Number) is { } order)
        {
            return order.Purpose switch
            {
                TradeOrderPurpose.Entry or TradeOrderPurpose.Add => (FillKind.Entry, null),
                TradeOrderPurpose.Milestone => (FillKind.Exit, TradeCloseReason.Milestone),
                _ => (FillKind.Exit, order.Reason ?? TradeCloseReason.Exchange)
            };
        }

        switch (fill.StopType)
        {
            case ExchangeStopType.StopLoss:
                // The stop of the trade nearer than the breakeven is the one that filled (change edit-trade-stop-and-plan,
                // design.md, decision 3).
                return (FillKind.Exit, trade.BreakevenAt is not null && !trade.StopInForce ? TradeCloseReason.Breakeven : TradeCloseReason.Stop);
            case ExchangeStopType.Trailing:
                return (FillKind.Exit, TradeCloseReason.Trailing);
            case ExchangeStopType.TakeProfit:
                return (FillKind.Exit, TradeCloseReason.Target);
        }

        return fill.Side == trade.Side ? (FillKind.Increase, null) : (FillKind.Exit, TradeCloseReason.Exchange);
    }

    /// <summary>
    ///     The fill as the trade keeps it.
    /// </summary>
    public static TradeFill ToTrade(ExchangeFill fill, Trade trade, IReadOnlyCollection<TradeOrder> orders)
    {
        (FillKind kind, TradeCloseReason? reason) = Of(fill, trade, orders);
        return new TradeFill(fill.ExecId, trade.Id, fill.Side, fill.Price, fill.Quantity, fill.Fee, kind, reason, fill.Time, fill.FeeState);
    }
}
