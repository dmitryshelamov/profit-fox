using MediatR;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The liquidations of a page of the chart of a pair (change redesign-pair-page, spec pair-liquidations «Ликвидации по
///     свечам»): over the window of the page of <see cref="GetPairChartQuery" /> with the same <see cref="Before" />, the
///     sums of longs and of shorts of each candle; the first page, without <see cref="Before" />, has the current candle
///     too. Its own query, as the open interest: the candles do not wait for it.
/// </summary>
public sealed record GetPairChartLiquidationsQuery(string Symbol, string? Timeframe, DateTimeOffset? Before) : IRequest<PairChartLiquidationsInternal?>;

/// <summary>
///     The liquidations of the candles of the page, oldest first, none for a candle without liquidations; that the service
///     still loads them. Null for a pair outside the set.
/// </summary>
public sealed record PairChartLiquidationsInternal(TimeSpan Timeframe, bool Loading, IReadOnlyList<LiquidationCandleInternal> Candles);

/// <summary>
///     The liquidations of longs and of shorts of the candle that opens at <see cref="Time" /> in USDT;
///     <see cref="Incomplete" /> when a minute of it was heard not wholly.
/// </summary>
public sealed record LiquidationCandleInternal(DateTimeOffset Time, decimal Longs, decimal Shorts, bool Incomplete);
