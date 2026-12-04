using ProfitFox.Domain.Entities.Trades;

namespace ProfitFox.Domain.ValueObjects.Trades;

/// <summary>
///     A row of the list of trades: the trade and the outcome of its idea as a fraction, read when the list is given — null
///     while the idea is open or once it was removed; and the orders of the levels of its plan (change add-profit-protection).
/// </summary>
public sealed record TradeListItem(Trade Trade, double? IdeaResult)
{
    public IReadOnlyList<TradeOrder> Milestones { get; init; } = [];

    /// <summary>
    ///     The stop orders of a trade on a share at the broker, ended or not (change take-moex-idea-trades, design.md,
    ///     decision 12): the rows of the screen tell a stop order left of a closed trade.
    /// </summary>
    public IReadOnlyList<TradeOrder> StopOrders { get; init; } = [];

    /// <summary>
    ///     The close order of the trade not sent yet, with its wait; null when none.
    /// </summary>
    public TradeOrder? Close { get; init; }

    /// <summary>
    ///     The adds to the position of the trade in their order, ended or not (change add-to-trade, design.md, decision 9).
    /// </summary>
    public IReadOnlyList<TradeOrder> Adds { get; init; } = [];

    /// <summary>
    ///     The name of the company of a share, from the snapshot of the market; null on Bybit.
    /// </summary>
    public string? Company { get; init; }

    /// <summary>
    ///     Whether a fee of the trade is still an estimate, and whether an estimate was not confirmed by the broker.
    /// </summary>
    public bool FeeEstimated { get; init; }

    public bool FeeUnconfirmed { get; init; }

    /// <summary>
    ///     The trading time left until the end of a trade on a share; null on Bybit or when not counted.
    /// </summary>
    public TimeSpan? TradingLeft { get; init; }

    /// <summary>
    ///     The length of the main session of the trading day now, or of the next one, for «+1 д» of a trade on a share (change
    ///     edit-share-trade-stop-and-end, design.md, decision 4); null on Bybit or when the calendar does not know it.
    /// </summary>
    public TimeSpan? Session { get; init; }
}
