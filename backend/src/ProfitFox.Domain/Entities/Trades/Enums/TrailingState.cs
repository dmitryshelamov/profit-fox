namespace ProfitFox.Domain.Entities.Trades.Enums;

/// <summary>
///     The trailing stop of a trade of a plan (change add-profit-protection, design.md, decision 6): not sent yet — or the plan
///     has none —, taken by the exchange, or refused with its reason. The bench does not put it back. One the owner took away
///     while the exchange held it is cleared at the exchange (change edit-trade-stop-and-plan, design.md, decision 8).
/// </summary>
public enum TrailingState
{
    None,
    Placed,
    Refused,
    Clearing
}
