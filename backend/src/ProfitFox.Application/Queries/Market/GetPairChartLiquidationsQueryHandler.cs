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
///     The liquidations of a page of the chart (change redesign-pair-page, spec pair-liquidations «Ликвидации по свечам»):
///     the sums of the service by the timeframe (design.md, decision 3) over the window of the page of candles — the
///     <see cref="GetPairChartQueryHandler.Page" /> closed candles before its end —, and on the first page the current
///     candle too, which grows while the page asks again. A candle with nothing liquidated has no value. The answer is kept
///     10 seconds (design.md, decision 6), one that still loads or failed 5; a read out of the time of the page answers that
///     the liquidations load.
/// </summary>
internal sealed class GetPairChartLiquidationsQueryHandler(ChartPairs pairs, IRecentHistory history, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairChartLiquidationsQuery, PairChartLiquidationsInternal?>
{
    /// <exception cref="IdeasRequestException">The timeframe is not one of the five.</exception>
    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public async Task<PairChartLiquidationsInternal?> Handle(GetPairChartLiquidationsQuery request, CancellationToken cancellationToken)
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
            return new PairChartLiquidationsInternal(timeframe, Loading: false, []);
        }

        string end = request.Before is { } before ? before.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) : "now";
        return await memory.Get(
            $"liquidations-chart:{pair.Id}:{timeframe.Ticks}:{end}",
            GetPairLiquidationsQueryHandler.Keep,
            () => Read(pair, request.Symbol, timeframe, request.Before),
            answer => answer.Loading,
            cancellationToken);
    }

    private async Task<PairChartLiquidationsInternal> Read(Instrument pair, string symbol, TimeSpan timeframe, DateTimeOffset? before)
    {
        DateTimeOffset end = Floor(before ?? time.GetUtcNow(), timeframe);
        DateTimeOffset from = end - (timeframe * GetPairChartQueryHandler.Page);
        // The first page ends after the current candle.
        DateTimeOffset to = before is null ? end + timeframe : end;
        RecentRead<LiquidationSum> read;
        try
        {
            IReadSteps steps = (reads ?? new PageReads(time)).Of(symbol);
            read = await history.LiquidationSums(pair.Id, timeframe, from, to, CancellationToken.None, steps);
        }
        catch (ReadTimedOutException)
        {
            read = RecentRead<LiquidationSum>.StillLoading;
        }

        if (read.Loading)
        {
            return new PairChartLiquidationsInternal(timeframe, Loading: true, []);
        }

        IReadOnlyList<LiquidationCandleInternal> candles =
        [
            .. read.Items
                .Where(candle => candle.Longs.Turnover + candle.Shorts.Turnover > 0)
                .OrderBy(candle => candle.Time)
                .Select(candle => new LiquidationCandleInternal(candle.Time, candle.Longs.Turnover, candle.Shorts.Turnover, !candle.Valid))
        ];
        return new PairChartLiquidationsInternal(timeframe, Loading: false, candles);
    }

    private static DateTimeOffset Floor(DateTimeOffset moment, TimeSpan interval)
    {
        return new DateTimeOffset(moment.UtcTicks - (moment.UtcTicks % interval.Ticks), TimeSpan.Zero);
    }
}
