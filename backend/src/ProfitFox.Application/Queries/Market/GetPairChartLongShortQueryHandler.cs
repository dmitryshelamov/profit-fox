using MediatR;

using ProfitFox.Application.Contracts.Preview;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The long/short ratio of a page of the chart (change redesign-pair-page, spec pair-long-short «Доля лонгов по свечам»):
///     the window of the page of candles — the <see cref="GetPairChartQueryHandler.Page" /> closed candles before its end —,
///     the last point inside each candle at the open of the candle. The service keeps a year: older candles have none. The
///     answer is kept 60 seconds (design.md, decision 6), one that still loads 5 seconds; each attempt of the read runs under
///     the limit of the page, and one out of time answers that the ratio loads.
/// </summary>
internal sealed class GetPairChartLongShortQueryHandler(ChartPairs pairs, IRecentHistory history, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairChartLongShortQuery, PairChartLongShortInternal?>
{
    /// <exception cref="IdeasRequestException">The timeframe is not one of the five.</exception>
    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public async Task<PairChartLongShortInternal?> Handle(GetPairChartLongShortQuery request, CancellationToken cancellationToken)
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
            return new PairChartLongShortInternal(timeframe, Loading: false, []);
        }

        string end = request.Before is { } before ? before.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture) : "now";
        return await memory.Get(
            $"long-short-chart:{pair.Id}:{timeframe.Ticks}:{end}",
            GetPairLongShortQueryHandler.Keep,
            () => Read(pair, request.Symbol, timeframe, request.Before ?? time.GetUtcNow()),
            answer => answer.Loading,
            cancellationToken);
    }

    private async Task<PairChartLongShortInternal> Read(Instrument pair, string symbol, TimeSpan timeframe, DateTimeOffset end)
    {
        DateTimeOffset to = Floor(end, timeframe);
        DateTimeOffset from = to - (timeframe * GetPairChartQueryHandler.Page);
        RecentRead<LongShortPoint> read;
        try
        {
            IReadSteps steps = (reads ?? new PageReads(time)).Of(symbol);
            read = await history.LongShortPoints(pair.Id, from, to, CancellationToken.None, steps);
        }
        catch (ReadTimedOutException)
        {
            read = RecentRead<LongShortPoint>.StillLoading;
        }

        if (read.Loading)
        {
            return new PairChartLongShortInternal(timeframe, Loading: true, []);
        }

        IReadOnlyList<LongShortPoint> points =
        [
            .. read.Items
                .GroupBy(point => Floor(point.Time, timeframe))
                .OrderBy(candle => candle.Key)
                .Select(candle => candle.MaxBy(point => point.Time)! with { Time = candle.Key })
        ];
        return new PairChartLongShortInternal(timeframe, Loading: false, points);
    }

    private static DateTimeOffset Floor(DateTimeOffset time, TimeSpan interval)
    {
        return new DateTimeOffset(time.UtcTicks - (time.UtcTicks % interval.Ticks), TimeSpan.Zero);
    }
}
