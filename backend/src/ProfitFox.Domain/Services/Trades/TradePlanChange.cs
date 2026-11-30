using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Domain.Services.Trades;

/// <summary>
///     The change of the levels and the trailing stop of an open trade by the owner (change edit-trade-stop-and-plan, design.md,
///     decision 6; spec trade-profit-protection «Смена рубежей сделки», «Смена трейлинга сделки»). The filled levels stay first
///     and count in the number of the levels and in the shares; a new level with the trigger and the share of an order standing
///     keeps that order; every other order of a level not filled is marked to be cancelled; a new level gets an order to place.
///     The trigger of the breakeven never changes.
/// </summary>
public static class TradePlanChange
{
    /// <summary>
    ///     The plan the trade would have: its filled levels, then <paramref name="levels" />, and the trailing stop.
    /// </summary>
    public static ProfitPlan Plan(TradeBook book, IReadOnlyList<ProfitLevel> levels, decimal? trailingTrigger, decimal? trailingDistance)
    {
        return book.Trade.Plan with { Levels = [.. Filled(book).Select(filled => filled.Level), .. levels], TrailingTrigger = trailingTrigger, TrailingDistance = trailingDistance };
    }

    /// <summary>
    ///     Every problem of the change, a level at its row <c>levels[n]</c>, the number and the sum of the levels at
    ///     <c>levels</c>, the trailing stop at its fields: the bounds of the settings of the risk; then, for a new level whose
    ///     order would be placed, a price the last price has already passed, at the target or beyond it, or below the least of
    ///     the pair. <paramref name="prices" /> are the prices of <see cref="Plan" />.
    /// </summary>
    public static IReadOnlyList<SettingsProblem> Check(TradeBook book, IReadOnlyList<ProfitLevel> levels, decimal? trailingTrigger, decimal? trailingDistance, ProfitPlanPricing prices, decimal last)
    {
        var problems = new List<SettingsProblem>();
        IReadOnlyList<(TradeOrder Order, ProfitLevel Level)> filled = Filled(book);
        if (filled.Count + levels.Count > TradeSettingsRules.MaxLevels)
        {
            problems.Add(new SettingsProblem("levels", "TooMany", "рубежей не больше пяти вместе с исполненными"));
        }

        decimal total = filled.Sum(item => item.Level.Share) + levels.Sum(level => level.Share);
        if (total > 100)
        {
            problems.Add(new SettingsProblem("levels", "Total", $"сумма долей с исполненными не больше 100 %: сейчас {TradeTexts.Price(total)} %"));
        }

        List<(TradeOrder Order, ProfitLevel Level)> standing = Standing(book);
        int sign = (int)book.Trade.Side;
        for (int index = 0; index < levels.Count; index++)
        {
            ProfitLevel level = levels[index];
            string field = $"levels[{index}]";
            if (level.Trigger is < TradeSettingsRules.MinLevelTrigger or > TradeSettingsRules.MaxLevelTrigger)
            {
                problems.Add(new SettingsProblem(field, "Range", "порог рубежа — от 0.1 до 50 %"));
                continue;
            }

            if (level.Share < 1 || level.Share > 100 || level.Share % 1 != 0)
            {
                problems.Add(new SettingsProblem(field, "Share", "доля рубежа — целое от 1 до 100 %"));
                continue;
            }

            if (filled.Any(item => item.Level.Trigger == level.Trigger) || levels.Take(index).Any(other => other.Trigger == level.Trigger))
            {
                problems.Add(new SettingsProblem(field, "Repeat", $"пороги рубежей не повторяются: +{TradeTexts.Price(level.Trigger)} %"));
                continue;
            }

            int taken = standing.FindIndex(item => item.Level == level);
            if (taken >= 0)
            {
                standing.RemoveAt(taken);
                continue;
            }

            ProfitLevelPrice price = prices.Levels[filled.Count + index];
            if ((last - price.Price) * sign >= 0)
            {
                problems.Add(new SettingsProblem(field, "Passed", $"цена {TradeTexts.Price(last)} уже прошла рубеж {TradeTexts.Price(price.Price)}"));
            }
            else if (price.Skip is { } skip)
            {
                problems.Add(new SettingsProblem(field, "Skip", $"рубеж {skip}"));
            }
        }

        problems.AddRange(TradeSettingsRules.CheckProfit(new ProfitPlan { TrailingTrigger = trailingTrigger, TrailingDistance = trailingDistance }));
        return problems;
    }

    /// <summary>
    ///     Writes the change into <paramref name="book" />: the plan of the trade, the numbers of the levels of the orders filled
    ///     and kept, the mark to cancel on every other order of a level not filled, and an order to place for each new level, at
    ///     the price and of the quantity of <paramref name="prices" />.
    /// </summary>
    /// <exception cref="InvalidOperationException">The trade is not open.</exception>
    public static void Apply(TradeBook book, IReadOnlyList<ProfitLevel> levels, decimal? trailingTrigger, decimal? trailingDistance, ProfitPlanPricing prices, DateTimeOffset now)
    {
        Trade trade = book.Trade;
        // Counted before the numbers of the levels of the orders change: they point into the plan of before.
        ProfitPlan next = Plan(book, levels, trailingTrigger, trailingDistance);
        IReadOnlyList<(TradeOrder Order, ProfitLevel Level)> filled = Filled(book);
        List<(TradeOrder Order, ProfitLevel Level)> standing = Standing(book);
        var kept = new HashSet<int>();
        for (int index = 0; index < filled.Count; index++)
        {
            book.Put(filled[index].Order with { Level = index + 1 });
            kept.Add(filled[index].Order.Number);
        }

        var placed = new List<TradeOrder>();
        for (int index = 0; index < levels.Count; index++)
        {
            int number = filled.Count + index + 1;
            int taken = standing.FindIndex(item => item.Level == levels[index]);
            if (taken >= 0)
            {
                book.Put(standing[taken].Order with { Level = number });
                kept.Add(standing[taken].Order.Number);
                standing.RemoveAt(taken);
                continue;
            }

            ProfitLevelPrice price = prices.Levels[number - 1];
            placed.Add(new TradeOrder(trade.Id, 0, TradeOrderPurpose.Milestone, TradeCloseReason.Milestone, price.Quantity, TradeOrderStatus.Pending, 0, now, null, null, now, price.Price, number));
        }

        foreach (TradeOrder order in book.Orders.Where(order => order.Purpose == TradeOrderPurpose.Milestone && !kept.Contains(order.Number) && !order.CancelRequested).ToList())
        {
            book.Put(order with { CancelRequested = true });
        }

        foreach (TradeOrder order in placed)
        {
            book.Put(order with { Number = book.NextNumber });
        }

        trade.ChangePlan(next.Levels, trailingTrigger, trailingDistance);
    }

    // The filled orders of the levels with their levels of the plan, in the order of the levels.
    private static IReadOnlyList<(TradeOrder Order, ProfitLevel Level)> Filled(TradeBook book)
    {
        return [.. Of(book).Where(item => item.Order.Status == TradeOrderStatus.Filled)];
    }

    // The orders of the levels standing or to be placed, not marked to cancel, with their levels of the plan.
    private static List<(TradeOrder Order, ProfitLevel Level)> Standing(TradeBook book)
    {
        return [.. Of(book).Where(item => item.Order.Status is TradeOrderStatus.Pending or TradeOrderStatus.Sent)];
    }

    private static IEnumerable<(TradeOrder Order, ProfitLevel Level)> Of(TradeBook book)
    {
        IReadOnlyList<ProfitLevel> plan = book.Trade.Plan.Levels;
        return book.Orders
            .Where(order => order is { Purpose: TradeOrderPurpose.Milestone, CancelRequested: false, Level: { } level } && level >= 1 && level <= plan.Count)
            .OrderBy(order => order.Level)
            .Select(order => (order, plan[order.Level!.Value - 1]));
    }
}
