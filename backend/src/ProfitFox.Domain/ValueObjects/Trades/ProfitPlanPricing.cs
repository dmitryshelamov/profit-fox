namespace ProfitFox.Domain.ValueObjects.Trades;

/// <summary>
///     A level of the plan in prices (change add-profit-protection, design.md, decision 3): its number from one, its trigger
///     and share in percent, the price of its order and its quantity, and why it is not placed — «дальше цели …», «меньше
///     минимума пары …» — or null when it is.
/// </summary>
public sealed record ProfitLevelPrice(int Number, decimal Trigger, decimal Share, decimal Price, decimal Quantity, string? Skip);

/// <summary>
///     The plan of a trade in prices (change add-profit-protection, design.md, decision 3): the price that moves the stop to
///     the breakeven and the breakeven, each level, the price that starts the trailing stop and its distance in the price.
///     A part not set is null, or no level.
/// </summary>
public sealed record ProfitPlanPricing(
    decimal? BreakevenTrigger,
    decimal? Breakeven,
    IReadOnlyList<ProfitLevelPrice> Levels,
    decimal? TrailingActive,
    decimal? TrailingDistance)
{
    public bool Equals(ProfitPlanPricing? other)
    {
        return other is not null && BreakevenTrigger == other.BreakevenTrigger && Breakeven == other.Breakeven && TrailingActive == other.TrailingActive
               && TrailingDistance == other.TrailingDistance && Levels.SequenceEqual(other.Levels);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(BreakevenTrigger, Breakeven, Levels.Count, TrailingActive, TrailingDistance);
    }
}
