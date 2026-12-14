namespace ProfitFox.Domain.Entities.Trades.Enums;

/// <summary>
///     Why a trade closed (spec idea-trades «Причина закрытия»): by its target or stop on the exchange, at the end of its
///     idea, by the owner's button, by the emergency stop, because its stop could not be put back, by a liquidation, by an
///     auto-deleveraging of the exchange, or by a fill on Bybit the bench did not make; and of the protection of the profit
///     (change add-profit-protection): by the stop moved to the breakeven, by the trailing stop, by the order of the last level;
///     and by the market once the stop counted by a new limit of the loss was no longer on the side of the loss from the price
///     (change apply-loss-limit-to-open-trades, design.md, decision 5).
/// </summary>
public enum TradeCloseReason
{
    Target,
    Stop,
    Time,
    Manual,
    Halt,
    NoStop,
    Liquidation,
    Adl,
    Exchange,
    Breakeven,
    Trailing,
    Milestone,
    LossLimit,

    /// <summary>
    ///     The broker closed the position by its margin call (change take-moex-idea-trades, design.md, decision 7).
    /// </summary>
    MarginCall
}
