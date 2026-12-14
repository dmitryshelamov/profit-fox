namespace ProfitFox.Domain.Entities.Trades.Enums;

/// <summary>
///     Where the stop of a trade comes from (spec trade-risk «Защитный стоп»): the stop of its idea, the price at the limit
///     of the loss of a trade, or the price the owner set by hand in the window of the trade, which no limit counts anew
///     (change hand-stop-over-loss-limit, design.md, decision 1).
/// </summary>
public enum StopSource
{
    Idea,
    Limit,
    Hand
}
