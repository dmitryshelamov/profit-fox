using MediatR;

using ProfitFox.Application.Contracts.Preview;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The open interest of the window of a page of the chart: <see cref="GetPairChartQueryHandler.Page" /> intervals before
///     the end of the page, a candle of open interest a candle with a point inside (change redesign-pair-page, spec
///     pair-indicators «OI свечами»); the line of OI draws their closes. The pair is found in the list of instruments kept for a minute (task 21.5).
///     Each attempt of the read — History, the REST — runs under the limit of the page (task 23.2): one out of time answers
///     that the open interest loads, and the page asks again by its own timer.
/// </summary>
internal sealed class GetPairOpenInterestQueryHandler(ChartPairs pairs, IRecentHistory history, TimeProvider time, PageReads? reads = null)
    : IRequestHandler<GetPairOpenInterestQuery, PairOpenInterestInternal?>
{
    /// <exception cref="IdeasRequestException">The timeframe is not one of the five.</exception>
    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public async Task<PairOpenInterestInternal?> Handle(GetPairOpenInterestQuery request, CancellationToken cancellationToken)
    {
        if (!Timeframes.TryParse(request.Timeframe, out TimeSpan timeframe))
        {
            throw new IdeasRequestException([new PreviewErrorInternal("InvalidTimeframe", $"таймфрейм — один из {Timeframes.Listed}") { Field = "timeframe" }]);
        }

        if (await pairs.Find(request.Symbol, cancellationToken) is not { } pair)
        {
            return null;
        }

        // A share of MOEX has no open interest (change add-moex-shares): nothing is asked of the service.
        if (pair.Exchange == Domain.ValueObjects.MarketData.Enums.Exchange.TInvest)
        {
            return new PairOpenInterestInternal(timeframe, Loading: false, []);
        }

        RecentRead<OpenInterestCandle> interest;
        try
        {
            IReadSteps steps = (reads ?? new PageReads(time)).Of(request.Symbol);
            interest = await history.OpenInterestCandles(pair.Id, timeframe, request.Before ?? time.GetUtcNow(), GetPairChartQueryHandler.Page, cancellationToken, steps);
        }
        catch (ReadTimedOutException)
        {
            interest = RecentRead<OpenInterestCandle>.StillLoading;
        }

        return new PairOpenInterestInternal(timeframe, interest.Loading, interest.Items);
    }
}
