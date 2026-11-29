using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Domain.Services.Trades;

/// <summary>
///     The prices of the plan of the protection of the profit (change add-profit-protection, design.md, decision 3): one pure
///     function the entry dialog calls from the price now and the taker fee, and the trading Worker from the mean price of the
///     entry and its fee, so the two never differ in the rounding.
///     <list type="bullet">
///         <item>the breakeven: <c>entry × (1 + sign × (fee of the entry + taker fee of the exit))</c>, to the step toward the profit;</item>
///         <item>the triggers, the price of a level and the start of the trailing: <c>entry × (1 + sign × percent / 100)</c>, to the
///         nearest step, but never on the entry or on its loss side — then the first step beyond the entry (review of the main
///         session, finding 9); rounding toward the profit instead would move the prices of the spec, <c>101.202</c> to <c>101.21</c>;</item>
///         <item>the trigger of the breakeven at least a step beyond the breakeven itself (finding 2);</item>
///         <item>the distance of the trailing: <c>entry × percent / 100</c>, to the nearest step and at least one step;</item>
///         <item>the quantity of a level: <c>quantity × share / 100</c>, down to the step of the quantity;</item>
///         <item>a level at the target or beyond it, or below the least quantity or value of the pair, is not placed, with the reason.</item>
///     </list>
/// </summary>
public static class ProfitPlanPrices
{
    /// <param name="plan">The plan.</param>
    /// <param name="side">The side of the trade.</param>
    /// <param name="entry">The price of the entry: the price now in the dialog, the mean price of the fills after it.</param>
    /// <param name="entryFee">The fee of the entry as a fraction of its value.</param>
    /// <param name="target">The target of the trade; null when it has none.</param>
    /// <param name="quantity">The quantity of the entry.</param>
    /// <param name="rules">The rules of the pair.</param>
    public static ProfitPlanPricing Of(ProfitPlan plan, TradeSide side, decimal entry, decimal entryFee, decimal? target, decimal quantity, PairRules rules)
    {
        int sign = (int)side;
        decimal tick = rules.TickSize;
        decimal exitFee = (decimal)TradeCosts.Default.TakerFee;

        decimal? breakeven = plan.BreakevenTrigger is null
            ? null
            : ProtectiveStop.ToStep(entry * (1 + sign * (entryFee + exitFee)), tick, sign > 0 ? MidpointRounding.ToPositiveInfinity : MidpointRounding.ToNegativeInfinity);
        decimal? trigger = null;
        if (plan.BreakevenTrigger is { } breakevenTrigger && breakeven is { } floor)
        {
            decimal moved = Move(entry, sign, breakevenTrigger, tick);
            // A trigger on the breakeven would move the stop onto the price itself, and Bybit refuses that every time.
            decimal least = floor + sign * (tick > 0 ? tick : 0m);
            trigger = (moved - least) * sign < 0 ? least : moved;
        }

        var levels = new List<ProfitLevelPrice>();
        for (int index = 0; index < plan.Levels.Count; index++)
        {
            ProfitLevel level = plan.Levels[index];
            decimal price = Move(entry, sign, level.Trigger, tick);
            decimal share = quantity * level.Share / 100m;
            decimal size = rules.QuantityStep > 0 ? decimal.Floor(share / rules.QuantityStep) * rules.QuantityStep : share;
            string? skip = target is { } goal && (price - goal) * sign >= 0
                ? $"дальше цели {TradeTexts.Price(goal)}"
                : size <= 0 || size < rules.MinQuantity || size * price < rules.MinNotional
                    ? $"меньше минимума пары {TradeTexts.Price(rules.MinQuantity)}"
                    : null;
            levels.Add(new ProfitLevelPrice(index + 1, level.Trigger, level.Share, price, size, skip));
        }

        decimal? active = null, distance = null;
        if (plan is { TrailingTrigger: { } start, TrailingDistance: { } away })
        {
            active = Move(entry, sign, start, tick);
            decimal step = ProtectiveStop.ToStep(entry * away / 100m, tick, MidpointRounding.AwayFromZero);
            distance = tick > 0 && step < tick ? tick : step;
        }

        return new ProfitPlanPricing(trigger, breakeven, levels, active, distance);
    }

    /// <summary>
    ///     The fee of the entry as a fraction of its value, from its fees and its value; the taker fee when nothing entered.
    /// </summary>
    public static decimal EntryFee(decimal fees, decimal value)
    {
        return value > 0 ? fees / value : (decimal)TradeCosts.Default.TakerFee;
    }

    private static decimal Move(decimal entry, int sign, decimal percent, decimal tick)
    {
        decimal price = ProtectiveStop.ToStep(entry * (1 + sign * percent / 100m), tick, MidpointRounding.AwayFromZero);
        if (tick <= 0)
        {
            return price;
        }

        // The first price on the step beyond the entry: a level at the entry or below it would sell at once at a loss.
        decimal beyond = ProtectiveStop.ToStep(entry, tick, sign > 0 ? MidpointRounding.ToPositiveInfinity : MidpointRounding.ToNegativeInfinity);
        if (beyond == entry)
        {
            beyond += sign * tick;
        }

        return (price - beyond) * sign < 0 ? beyond : price;
    }
}
