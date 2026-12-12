using System.Globalization;

using MediatR;

using ProfitFox.Application.Contracts.Preview;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The map of the book of a page of the chart (change add-pair-order-book, design.md, decision 8; spec pair-indicators
///     «Карта стакана на графике»): the columns of the service by the timeframe over the window of the page of candles — the
///     <see cref="GetPairChartQueryHandler.Page" /> closed candles before its end —, from no earlier than the service keeps
///     them (10 days of <c>5m</c>, 90 days of <c>15m</c> to <c>4h</c>, 730 days of <c>1d</c>); a window wholly older is an
///     empty answer without a request. The current candle has no column: the service gives none of a period that goes on.
///     The columns of closed candles do not change: the answer is kept 5 minutes. A failure is that of the service.
/// </summary>
internal sealed class GetPairChartBookMapQueryHandler(ChartPairs pairs, IPairOrderBook book, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairChartBookMapQuery, PairChartBookMapInternal?>
{
    /// <summary>
    ///     How long the map of a page is kept (design.md, decision 8).
    /// </summary>
    public static readonly TimeSpan Keep = TimeSpan.FromMinutes(5);

    /// <exception cref="IdeasRequestException">The timeframe is not one of the five.</exception>
    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public async Task<PairChartBookMapInternal?> Handle(GetPairChartBookMapQuery request, CancellationToken cancellationToken)
    {
        if (!Timeframes.TryParse(request.Timeframe, out TimeSpan timeframe))
        {
            throw new IdeasRequestException([new PreviewErrorInternal("InvalidTimeframe", $"таймфрейм — один из {Timeframes.Listed}") { Field = "timeframe" }]);
        }

        if (await pairs.Find(request.Symbol, cancellationToken) is not { } pair)
        {
            return null;
        }

        TimeSpan kept = BookMap.Kept(timeframe);
        if (pair.Exchange == Exchange.TInvest)
        {
            return new PairChartBookMapInternal(timeframe, kept, new BookMap(0.001m, []));
        }

        string end = request.Before is { } before ? before.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) : "now";
        return await memory.Get(
            $"book-map-chart:{pair.Id}:{timeframe.Ticks}:{end}",
            Keep,
            () => Read(pair.Id, request.Symbol, timeframe, kept, request.Before),
            brief: null,
            cancellationToken);
    }

    private async Task<PairChartBookMapInternal> Read(string instrumentId, string symbol, TimeSpan timeframe, TimeSpan kept, DateTimeOffset? before)
    {
        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset to = Floor(before ?? now, timeframe);
        DateTimeOffset from = Max(to - (timeframe * GetPairChartQueryHandler.Page), Floor(now - kept, timeframe));
        if (from >= to)
        {
            return new PairChartBookMapInternal(timeframe, kept, new BookMap(0.001m, []));
        }

        try
        {
            BookMap map = await book.Map(instrumentId, timeframe, from, to, CancellationToken.None, (reads ?? new PageReads(time)).Of(symbol));
            return new PairChartBookMapInternal(timeframe, kept, map with { Columns = [.. map.Columns.OrderBy(column => column.Time)] });
        }
        catch (ReadTimedOutException exception)
        {
            throw new HistoryUnavailableException("The map of the order book did not come within the limit of the page.", exception);
        }
    }

    private static DateTimeOffset Floor(DateTimeOffset moment, TimeSpan interval)
    {
        return new DateTimeOffset(moment.UtcTicks - (moment.UtcTicks % interval.Ticks), TimeSpan.Zero);
    }

    private static DateTimeOffset Max(DateTimeOffset left, DateTimeOffset right)
    {
        return left > right ? left : right;
    }
}
