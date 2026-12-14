namespace ProfitFox.Domain.ValueObjects.Ideas;

/// <summary>
///     The shares in the state of the scanner while a strategy is enabled on them (change add-moex-ideas, design.md,
///     decisions 8 and 10; spec strategy-ideas «Состояние сканера по акциям»): whether the main session goes, the start of the
///     next one when the schedule knows it, whether the feed of shares is silent within the session, and by timeframe the
///     fewest candles a warm-up of a share got with the depth of the warm-up — fewer when the history of shares is shorter.
/// </summary>
public sealed record ShareScannerState(bool Open, DateTimeOffset? NextOpen, bool Silent, IReadOnlyDictionary<string, int> Warmup, int WarmupCandles);
