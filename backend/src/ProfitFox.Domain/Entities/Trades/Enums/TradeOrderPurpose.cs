namespace ProfitFox.Domain.Entities.Trades.Enums;

/// <summary>
///     What an order of the bench is for (design.md, decision 4): the entry of a trade, its close, or the limit order
///     of a level of its plan, which only makes the position smaller (change add-profit-protection, design.md, decision 5).
/// </summary>
public enum TradeOrderPurpose
{
    Entry,
    Close,
    Milestone,

    /// <summary>
    ///     The stop-loss stop order of a trade on a share at the broker (change take-moex-idea-trades, design.md, decision 5).
    /// </summary>
    Stop,

    /// <summary>
    ///     The take-profit stop order of a trade on a share at the broker (change take-moex-idea-trades, design.md, decision 5).
    /// </summary>
    Target,

    /// <summary>
    ///     A market order of the side of the trade that makes its position bigger by a sum the owner gave (change add-to-trade,
    ///     design.md, decision 1): written before it is sent, as the entry is, and its fills count as the entry.
    /// </summary>
    Add
}
