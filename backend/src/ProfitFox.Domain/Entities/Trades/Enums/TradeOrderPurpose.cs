namespace ProfitFox.Domain.Entities.Trades.Enums;

/// <summary>
///     What an order of the bench is for (design.md, decision 4): the entry of a trade, its close, or the limit order
///     of a level of its plan, which only makes the position smaller (change add-profit-protection, design.md, decision 5).
/// </summary>
public enum TradeOrderPurpose
{
    Entry,
    Close,
    Milestone
}
