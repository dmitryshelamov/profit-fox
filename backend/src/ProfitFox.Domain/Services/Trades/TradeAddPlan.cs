using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Domain.Services.Trades;

/// <summary>
///     The plan of an open trade once an add to its position filled (change add-to-trade, design.md, decision 5; spec
///     trade-profit-protection «План после добавки»): the prices of the plan are counted from the new mean price of the entry
///     and the shares of the levels from everything that entered. Every order of a level not filled is marked to be cancelled
///     and every level without a filled order gets a new order to place, so the orders never sell more than the position: the
///     new ones go only once the old ones are cancelled. The trailing stop goes to the exchange anew. A stop moved to the
///     breakeven moves to the new breakeven when the price is past it; otherwise the move is taken back and waits for its
///     trigger from the new mean price.
/// </summary>
public static class TradeAddPlan
{
    /// <summary>
    ///     Writes the plan after the add into <paramref name="book" />; <paramref name="last" /> is the price of the pair now,
    ///     null when it is not known. Returns whether the stop of the trade must go to the exchange again: the move to the
    ///     breakeven was taken back.
    /// </summary>
    public static bool Apply(TradeBook book, PairRules rules, decimal? last, DateTimeOffset now)
    {
        Trade trade = book.Trade;
        if (trade.State != TradeState.Open || trade.Plan.Empty || trade.Numbers.EntryPrice is not { } entry)
        {
            return false;
        }

        TradeFill[] entries = [.. book.Fills.Where(fill => fill.Kind == FillKind.Entry)];
        decimal fee = ProfitPlanPrices.EntryFee(entries.Sum(fill => fill.Fee), entries.Sum(fill => fill.Quantity * fill.Price));
        ProfitPlanPricing prices = ProfitPlanPrices.Of(trade.Plan, trade.Side, entry, fee, trade.Target, trade.Numbers.Entered, rules);

        List<TradeOrder> levels = [.. book.Orders.Where(order => order.Purpose == TradeOrderPurpose.Milestone)];
        // No order of a level written yet: the plan writes them from the new prices once the entry ended.
        if (levels.Count > 0)
        {
            HashSet<int> filled = [.. levels.Where(order => order is { Status: TradeOrderStatus.Filled, CancelRequested: false, Level: not null }).Select(order => order.Level!.Value)];
            foreach (TradeOrder order in levels.Where(order => order is { Status: TradeOrderStatus.Pending or TradeOrderStatus.Sent, CancelRequested: false }))
            {
                book.Put(order with { CancelRequested = true });
            }

            foreach (ProfitLevelPrice level in prices.Levels.Where(level => !filled.Contains(level.Number)))
            {
                book.Put(new TradeOrder(
                    trade.Id,
                    book.NextNumber,
                    TradeOrderPurpose.Milestone,
                    TradeCloseReason.Milestone,
                    level.Quantity,
                    level.Skip is null ? TradeOrderStatus.Pending : TradeOrderStatus.Rejected,
                    0,
                    now,
                    null,
                    level.Skip,
                    now,
                    level.Price,
                    level.Number));
            }
        }

        if (trade.Plan.Trailing && trade.Trailing is TrailingState.Placed or TrailingState.Refused)
        {
            trade.Trailing = TrailingState.None;
            trade.TrailingRefusal = null;
        }

        if (trade.BreakevenStop is null)
        {
            return false;
        }

        int sign = (int)trade.Side;
        if (prices.Breakeven is { } breakeven && last is { } price && (price - breakeven) * sign > 0)
        {
            trade.BreakevenStop = breakeven;
            trade.BreakevenAt = null;
            return false;
        }

        trade.BreakevenStop = null;
        trade.BreakevenAt = null;
        trade.StopMoved = true;
        return true;
    }
}
