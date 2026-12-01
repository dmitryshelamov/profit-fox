namespace ProfitFox.Domain.ValueObjects.Lists;

/// <summary>
///     A row of the summary of the journal (spec strategy-ideas «Сводка журнала»): a strategy with its version and a
///     timeframe, its closed ideas, the share of those in the plus, the mean outcome as a fraction and the sum in USDT; one row an
///     exchange, the sum of the ideas of shares in roubles and never with that in USDT (change add-moex-ideas, design.md,
///     decision 7) — each sum empty when the row has no idea of its currency.
/// </summary>
public sealed record IdeaSummary(Guid StrategyId, string Strategy, int Version, string Timeframe, int Ideas, double Wins, double Mean, double? Sum, double? SumRub = null, string Exchange = "bybit");
