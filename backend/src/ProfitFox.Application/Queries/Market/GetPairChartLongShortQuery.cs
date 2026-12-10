using MediatR;

using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The long/short ratio of a page of the chart of a pair (change redesign-pair-page, spec pair-long-short «Доля лонгов по
///     свечам»): over the window of the page of <see cref="GetPairChartQuery" /> with the same <see cref="Before" />, the
///     last point inside each candle. Its own query, as the open interest: the candles do not wait for it.
/// </summary>
public sealed record GetPairChartLongShortQuery(string Symbol, string? Timeframe, DateTimeOffset? Before) : IRequest<PairChartLongShortInternal?>;

/// <summary>
///     The ratio of the candles of the page, one point a candle at its open, none for a candle without a point; that the
///     service still loads it. Null for a pair outside the set.
/// </summary>
public sealed record PairChartLongShortInternal(TimeSpan Timeframe, bool Loading, IReadOnlyList<LongShortPoint> Points);
