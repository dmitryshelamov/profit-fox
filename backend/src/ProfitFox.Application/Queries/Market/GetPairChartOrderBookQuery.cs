using MediatR;

using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The book of a page of the chart of a pair (change add-pair-order-book, design.md, decision 4; spec pair-indicators
///     «Панели глубины и перевеса стакана», «Панели спреда и проскальзывания»): over the window of the page of
///     <see cref="GetPairChartQuery" /> with the same <see cref="Before" />, one row of the minutes of the book a candle; the
///     first page, without <see cref="Before" />, has the current candle too, from the minutes stored of it.
/// </summary>
public sealed record GetPairChartOrderBookQuery(string Symbol, string? Timeframe, DateTimeOffset? Before) : IRequest<PairChartOrderBookInternal?>;

/// <summary>
///     The rows of the book of the candles of the page, oldest first, none for a candle without minutes. Null for a pair
///     outside the set; a share of MOEX has none.
/// </summary>
public sealed record PairChartOrderBookInternal(TimeSpan Timeframe, IReadOnlyList<BookMinute> Candles);
