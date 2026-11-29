namespace ProfitFox.Domain.ValueObjects.Trades;

/// <summary>
///     A level of the plan (change add-profit-protection, design.md, decision 2): the price passed the trigger — a move from
///     the price of the entry in the way of the trade, in percent — and the share of the quantity at the entry to sell there,
///     a whole percent.
/// </summary>
public sealed record ProfitLevel(decimal Trigger, decimal Share);

/// <summary>
///     The plan of the protection of the profit (change add-profit-protection, design.md, decision 2; spec
///     trade-profit-protection «Параметры фиксации прибыли»): the trigger of the breakeven, the levels, and the trigger and
///     the distance of the trailing stop — every number in percent of the price of the entry, every part optional. The
///     settings keep one, and a trade gets it at the click; <see cref="None" /> is a trade led without the protection. Two
///     plans of the same numbers are equal: the order of the levels counts.
/// </summary>
public sealed record ProfitPlan
{
    public static readonly ProfitPlan None = new ProfitPlan();

    public decimal? BreakevenTrigger { get; init; }

    public IReadOnlyList<ProfitLevel> Levels { get; init; } = [];

    public decimal? TrailingTrigger { get; init; }

    public decimal? TrailingDistance { get; init; }

    /// <summary>
    ///     No part is set: a trade of the plan is led as one without it.
    /// </summary>
    public bool Empty => BreakevenTrigger is null && Levels.Count == 0 && TrailingTrigger is null && TrailingDistance is null;

    /// <summary>
    ///     The trailing stop is set: both of its numbers.
    /// </summary>
    public bool Trailing => TrailingTrigger is not null && TrailingDistance is not null;

    public bool Equals(ProfitPlan? other)
    {
        return other is not null && BreakevenTrigger == other.BreakevenTrigger && TrailingTrigger == other.TrailingTrigger
               && TrailingDistance == other.TrailingDistance && Levels.SequenceEqual(other.Levels);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(BreakevenTrigger);
        hash.Add(TrailingTrigger);
        hash.Add(TrailingDistance);
        foreach (ProfitLevel level in Levels)
        {
            hash.Add(level);
        }

        return hash.ToHashCode();
    }
}
