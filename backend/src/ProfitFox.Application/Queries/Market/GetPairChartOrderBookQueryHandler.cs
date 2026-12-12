using System.Globalization;

using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Contracts.Preview;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The book of a page of the chart (change add-pair-order-book, design.md, decision 4; spec pair-indicators «Панели
///     глубины и перевеса стакана», «Панели спреда и проскальзывания»): the minutes of the book of the service by the
///     timeframe over the window of the page of candles — the <see cref="GetPairChartQueryHandler.Page" /> closed candles
///     before its end —, and on the first page the current candle too, from the minutes stored of it. A candle without
///     minutes has no row. The answer is kept 10 seconds, as those of the other panels, and the first page of <c>1d</c> a
///     minute (owner's decision 2026-12-12): it sums the minutes since the start of the collection of the book; a failure,
///     and a read out of the time of the page, is a failure of the service, which the panel tells with «Повторить».
/// </summary>
internal sealed class GetPairChartOrderBookQueryHandler(ChartPairs pairs, IPairOrderBook book, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairChartOrderBookQuery, PairChartOrderBookInternal?>
{
    /// <summary>
    ///     How long the first page of <c>1d</c> is kept (design.md, decision 4).
    /// </summary>
    public static readonly TimeSpan DayFirstPageKeep = TimeSpan.FromMinutes(1);

    /// <exception cref="IdeasRequestException">The timeframe is not one of the five.</exception>
    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public async Task<PairChartOrderBookInternal?> Handle(GetPairChartOrderBookQuery request, CancellationToken cancellationToken)
    {
        if (!Timeframes.TryParse(request.Timeframe, out TimeSpan timeframe))
        {
            throw new IdeasRequestException([new PreviewErrorInternal("InvalidTimeframe", $"таймфрейм — один из {Timeframes.Listed}") { Field = "timeframe" }]);
        }

        if (await pairs.Find(request.Symbol, cancellationToken) is not { } pair)
        {
            return null;
        }

        if (pair.Exchange == Exchange.TInvest)
        {
            return new PairChartOrderBookInternal(timeframe, []);
        }

        string end = request.Before is { } before ? before.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) : "now";
        return await memory.Get(
            $"order-book-chart:{pair.Id}:{timeframe.Ticks}:{end}",
            request.Before is null && timeframe == TimeSpan.FromDays(1) ? DayFirstPageKeep : GetPairLiquidationsQueryHandler.Keep,
            () => Read(pair, request.Symbol, timeframe, request.Before),
            brief: null,
            cancellationToken);
    }

    private async Task<PairChartOrderBookInternal> Read(Instrument pair, string symbol, TimeSpan timeframe, DateTimeOffset? before)
    {
        DateTimeOffset end = Floor(before ?? time.GetUtcNow(), timeframe);
        DateTimeOffset from = end - (timeframe * GetPairChartQueryHandler.Page);
        // The first page ends after the current candle.
        DateTimeOffset to = before is null ? end + timeframe : end;
        try
        {
            IReadOnlyList<BookMinute> rows = await book.Minutes(pair.Id, timeframe, from, to, CancellationToken.None, (reads ?? new PageReads(time)).Of(symbol));
            return new PairChartOrderBookInternal(timeframe, [.. rows.OrderBy(row => row.Time)]);
        }
        catch (ReadTimedOutException exception)
        {
            throw new HistoryUnavailableException("The minutes of the order book did not come within the limit of the page.", exception);
        }
    }

    private static DateTimeOffset Floor(DateTimeOffset moment, TimeSpan interval)
    {
        return new DateTimeOffset(moment.UtcTicks - (moment.UtcTicks % interval.Ticks), TimeSpan.Zero);
    }
}
