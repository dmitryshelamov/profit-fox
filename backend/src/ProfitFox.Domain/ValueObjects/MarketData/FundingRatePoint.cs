namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     The rate of the next funding payment of a pair as the exchange tells it at <see cref="Time" />, a fraction (change
///     redesign-pair-page, spec pair-indicators «Прогнозная ставка фандинга»). It changes until the payment.
/// </summary>
public sealed record FundingRatePoint(DateTimeOffset Time, decimal Rate);
