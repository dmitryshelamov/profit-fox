namespace ProfitFox.Domain.ValueObjects.Trades;

/// <summary>
///     The rules of a USDT perpetual at the exchange (<c>/v5/market/instruments-info</c>; design.md, decision 7): the step
///     and the least of the quantity, the least value of an order, the step of the price, the greatest leverage, whether
///     it trades now, and how often it settles funding (change add-idea-candidate-shadow, review finding 5); null when the
///     exchange does not say.
/// </summary>
public sealed record PairRules(string Symbol, decimal QuantityStep, decimal MinQuantity, decimal MinNotional, decimal TickSize, decimal MaxLeverage, bool Trading, TimeSpan? FundingInterval = null);
