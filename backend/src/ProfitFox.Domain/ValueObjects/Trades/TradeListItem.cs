using ProfitFox.Domain.Entities.Trades;

namespace ProfitFox.Domain.ValueObjects.Trades;

/// <summary>
///     A row of the list of trades: the trade and the outcome of its idea as a fraction, read when the list is given — null
///     while the idea is open or once it was removed; and the orders of the levels of its plan (change add-profit-protection).
/// </summary>
public sealed record TradeListItem(Trade Trade, double? IdeaResult)
{
    public IReadOnlyList<TradeOrder> Milestones { get; init; } = [];
}
