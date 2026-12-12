using MediatR;

using ProfitFox.Domain.ValueObjects.Market;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The walls of a page of the chart of a pair (change add-pair-order-book, design.md, decision 7; spec pair-indicators
///     «Стены стакана на графике»): over the window of the page of <see cref="GetPairChartQuery" /> with the same
///     <see cref="Before" />, the walls to draw; the first page, without <see cref="Before" />, has the open walls of the
///     book now too.
/// </summary>
public sealed record GetPairChartWallsQuery(string Symbol, string? Timeframe, DateTimeOffset? Before) : IRequest<PairChartWallsInternal?>;

/// <summary>
///     The walls of a page of the chart: the threshold of a wall of the pair, null without one, and each wall to draw with the
///     open time of the candle it started in and of the candle it ended in, null while it stands. Null for a pair outside the
///     set; a share of MOEX has none.
/// </summary>
public sealed record PairChartWallsInternal(TimeSpan Timeframe, decimal? WallThreshold, IReadOnlyList<ChartWallInternal> Walls);

/// <summary>
///     A wall on the chart: the candle it started in, the candle it ended in — null while it stands —, and the wall as the tab
///     shows it.
/// </summary>
public sealed record ChartWallInternal(DateTimeOffset From, DateTimeOffset? Until, BookWallRow Row);
