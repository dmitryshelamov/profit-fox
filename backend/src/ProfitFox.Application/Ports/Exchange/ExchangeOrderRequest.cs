using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Application.Ports.Exchange;

/// <summary>
///     An order of the bench (change take-idea-trades, design.md, decision 4): the pair, the side, the quantity and the link
///     id; an entry carries the stop and, when there is one, the target of the position, a close only makes the position
///     smaller. Without a price it is a market order; with one a limit order good till cancelled — the order of a level of the
///     plan, which only makes the position smaller (change add-profit-protection, design.md, decision 5).
/// </summary>
public sealed record ExchangeOrderRequest(string Symbol, TradeSide Side, decimal Quantity, string LinkId, decimal? Stop, decimal? Target, bool ReduceOnly, decimal? Price = null);
