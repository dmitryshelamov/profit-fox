using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Contracts.Trades;

/// <summary>
///     One trade as its window shows it (change edit-trade-stop-and-plan, design.md, decision 9): its row of the list, the
///     price of the limit of the loss of the settings now from its price of the click — null without a limit —, and the price
///     of its breakeven as the trading Worker counts it — null without a trigger, an entry or the rules of the pair.
/// </summary>
public sealed record TradeWindowInternal(TradeListItem Item, decimal? LimitStop, decimal? Breakeven = null);
