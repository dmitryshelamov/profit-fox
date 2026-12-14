using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Application.Contracts.Trades;

/// <summary>
///     A trade a new limit of the loss would give another stop (change apply-loss-limit-to-open-trades, design.md, decision 6;
///     spec trade-risk «Предупреждение о смене предела»): its pair and side, its stop now and the new one with where it comes
///     from, whether it would close by the market by the price now, and the move of the price now from the price of the click
///     in percent — below nought against the trade —, null with <see cref="PriceKnown" /> false when Bybit gave no price.
/// </summary>
public sealed record LossLimitPreviewRow(
    Guid TradeId,
    string Symbol,
    TradeSide Side,
    decimal Stop,
    decimal NewStop,
    StopSource NewSource,
    bool Closes,
    decimal? LossPercent,
    bool PriceKnown);
