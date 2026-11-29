namespace ProfitFox.Domain.ValueObjects.Trades;

/// <summary>
///     What the entry dialog tells of the protection of the profit (change add-profit-protection, spec trade-profit-protection
///     «План в расчёте входа»): the switch is off, it is on and no part is set, or the trade gets a plan.
/// </summary>
public enum EntryProfitState
{
    Off,
    Empty,
    Planned
}

/// <summary>
///     The plan of the protection of the profit in the count of an entry: its state, the plan of the settings, and its prices
///     estimated from the price now — null unless planned, or when the pair has no price or rules.
/// </summary>
public sealed record EntryProfitPlan(EntryProfitState State, ProfitPlan Plan, ProfitPlanPricing? Prices);
