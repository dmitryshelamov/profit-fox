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
///     The predicted funding rate of a page of the chart (change redesign-pair-page, spec pair-indicators «Прогнозная ставка
///     фандинга»): the last point of the rate of each candle by the timeframe (design.md, decision 3) over the window of the
///     page of candles — the <see cref="GetPairChartQueryHandler.Page" /> closed candles before its end —, and on the first
///     page the current candle too. The answer is kept 60 seconds (design.md, decision 6), one that loads or failed 5.
/// </summary>
internal sealed class GetPairChartFundingRateQueryHandler(ChartPairs pairs, IRecentHistory history, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairChartFundingRateQuery, PairChartFundingRateInternal?>
{
    /// <exception cref="IdeasRequestException">The timeframe is not one of the five.</exception>
    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public async Task<PairChartFundingRateInternal?> Handle(GetPairChartFundingRateQuery request, CancellationToken cancellationToken)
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
            return new PairChartFundingRateInternal(timeframe, Loading: false, []);
        }

        string end = request.Before is { } before ? before.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) : "now";
        return await memory.Get(
            $"funding-rate-chart:{pair.Id}:{timeframe.Ticks}:{end}",
            GetPairFundingQueryHandler.Keep,
            () => Read(pair, request.Symbol, timeframe, request.Before),
            answer => answer.Loading,
            cancellationToken);
    }

    private async Task<PairChartFundingRateInternal> Read(Instrument pair, string symbol, TimeSpan timeframe, DateTimeOffset? before)
    {
        DateTimeOffset end = Floor(before ?? time.GetUtcNow(), timeframe);
        DateTimeOffset from = end - (timeframe * GetPairChartQueryHandler.Page);
        // The first page ends after the current candle.
        DateTimeOffset to = before is null ? end + timeframe : end;
        RecentRead<FundingRatePoint> read;
        try
        {
            IReadSteps steps = (reads ?? new PageReads(time)).Of(symbol);
            read = await history.FundingRates(pair.Id, timeframe, from, to, CancellationToken.None, steps);
        }
        catch (ReadTimedOutException)
        {
            read = RecentRead<FundingRatePoint>.StillLoading;
        }

        return read.Loading
            ? new PairChartFundingRateInternal(timeframe, Loading: true, [])
            : new PairChartFundingRateInternal(timeframe, Loading: false, [.. read.Items.OrderBy(point => point.Time)]);
    }

    private static DateTimeOffset Floor(DateTimeOffset moment, TimeSpan interval)
    {
        return new DateTimeOffset(moment.UtcTicks - (moment.UtcTicks % interval.Ticks), TimeSpan.Zero);
    }
}
