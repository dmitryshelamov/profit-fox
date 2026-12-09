namespace ProfitFox.Presentation.Contracts.Market;

/// <summary>
///     The liquidations of a pair (change redesign-pair-page, spec pair-liquidations «Ликвидации в ответе API»): the ten
///     windows of 5 minutes to 24 hours that end now with the liquidations of longs and of shorts in USDT, and the twenty
///     largest minutes of the day, largest first; <see cref="Loading" /> while the service loads them. A share of MOEX has no
///     window and no minute.
/// </summary>
public sealed record PairLiquidationsResponse(string Symbol, bool Loading, IReadOnlyList<LiquidationWindowResponse> Windows, IReadOnlyList<LiquidationMinuteResponse> Largest);

/// <summary>
///     The liquidations of longs and of shorts of a window of <see cref="Minutes" /> in USDT, 0 without any;
///     <see cref="Incomplete" /> when a minute of it was heard not wholly — the sums are then what was heard.
/// </summary>
public sealed record LiquidationWindowResponse(int Minutes, double Longs, double Shorts, bool Incomplete);

/// <summary>
///     A minute of liquidations: its open in milliseconds, the liquidations of longs and of shorts in USDT, how many there
///     were, and whether it was heard not wholly.
/// </summary>
public sealed record LiquidationMinuteResponse(long Time, double Longs, double Shorts, int Count, bool Incomplete);

/// <summary>
///     The liquidations of a page of the chart of a pair (change redesign-pair-page, spec pair-liquidations «Ликвидации по
///     свечам»): the liquidations of longs and of shorts of each candle in USDT at its open, in milliseconds; none for a
///     candle without liquidations; the first page has the current candle too. <see cref="Loading" /> while the service loads
///     them.
/// </summary>
public sealed record PairChartLiquidationsResponse(string Symbol, string Timeframe, bool Loading, IReadOnlyList<LiquidationCandleResponse> Candles);

/// <summary>
///     The liquidations of a candle: its open in milliseconds, those of longs and of shorts in USDT, and whether a minute of
///     it was heard not wholly.
/// </summary>
public sealed record LiquidationCandleResponse(long Time, double Longs, double Shorts, bool Incomplete);
