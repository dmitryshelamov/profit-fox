using MediatR;

using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The predicted funding rate of a page of the chart of a pair (change redesign-pair-page, spec pair-indicators
///     «Прогнозная ставка фандинга»): over the window of the page of <see cref="GetPairChartQuery" /> with the same
///     <see cref="Before" />, the last point of the rate inside each candle; the first page, without <see cref="Before" />,
///     has the current candle too.
/// </summary>
public sealed record GetPairChartFundingRateQuery(string Symbol, string? Timeframe, DateTimeOffset? Before) : IRequest<PairChartFundingRateInternal?>;

/// <summary>
///     The rate of the candles of the page at their open, none for a candle without a point; that the service still loads
///     it. Null for a pair outside the set.
/// </summary>
public sealed record PairChartFundingRateInternal(TimeSpan Timeframe, bool Loading, IReadOnlyList<FundingRatePoint> Points)
{
    /// <summary>
    ///     The opens of the candles of the page a payment fell in, oldest first, each once (spec «Прогнозная ставка
    ///     фандинга»: the dots of the payments).
    /// </summary>
    public IReadOnlyList<DateTimeOffset> Payments { get; init; } = [];

    /// <summary>
    ///     Whether the payments failed or still load: the line has no dots, and the answer is kept as briefly as a failure
    ///     (closing review of group 11).
    /// </summary>
    public bool Partial { get; init; }
}
