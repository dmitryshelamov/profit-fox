using MediatR;

using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     A page of the chart of a pair (change add-ideas-and-market, design.md, decision 9; spec market-overview «График пары»,
///     «OI и фандинг под графиком»): the closed candles of the timeframe before <see cref="Before" /> — up to now when not
///     given — and the funding payments over the same time. The open interest comes by its own query (task 19.7).
/// </summary>
public sealed record GetPairChartQuery(string Symbol, string? Timeframe, DateTimeOffset? Before) : IRequest<PairChartInternal?>;

/// <summary>
///     The page of the chart, or that the service is still loading the history of the pair; null for a pair outside the set.
///     <see cref="HistoryEnd" /> — there is no page before this one (second round of add-moex-shares, finding 9): for a pair a
///     page of fewer than 500 candles with trades, as the page counted it before; for a share a page whose windows the history
///     of the service or the calendar does not all reach — a quiet share has windows without a candle and more history before
///     them.
/// </summary>
public sealed record PairChartInternal(
    TimeSpan Timeframe,
    bool Loading,
    IReadOnlyList<HistoryCandle> Candles,
    IReadOnlyList<HistoryPayment> Funding)
{
    public bool HistoryEnd { get; init; }
}
