using MediatR;

using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The map of the book of a page of the chart of a pair (change add-pair-order-book, design.md, decision 8; spec
///     pair-indicators «Карта стакана на графике»): over the window of the page of <see cref="GetPairChartQuery" /> with the
///     same <see cref="Before" />, a column a closed candle, as far back as the service keeps them.
/// </summary>
public sealed record GetPairChartBookMapQuery(string Symbol, string? Timeframe, DateTimeOffset? Before) : IRequest<PairChartBookMapInternal?>;

/// <summary>
///     The columns of the map of the page, oldest first, the step of its rows, and how long the service keeps the columns of
///     the timeframe. Null for a pair outside the set; a share of MOEX has none.
/// </summary>
public sealed record PairChartBookMapInternal(TimeSpan Timeframe, TimeSpan Kept, BookMap Map);
