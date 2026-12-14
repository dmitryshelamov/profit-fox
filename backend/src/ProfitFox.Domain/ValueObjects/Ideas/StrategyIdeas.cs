using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Domain.ValueObjects.Ideas;

/// <summary>
///     Whether a strategy gives ideas and on which timeframes (change add-ideas-and-market, spec strategy-ideas «Включение
///     идей у стратегии»), on one exchange: the pairs of Bybit, or the shares of T-Invest (change add-moex-ideas, design.md,
///     decision 1) — a strategy has an inclusion of each, apart.
/// </summary>
public sealed record StrategyIdeas(Guid StrategyId, bool Enabled, IReadOnlyList<TimeSpan> Timeframes, Exchange Exchange = Exchange.Bybit);
