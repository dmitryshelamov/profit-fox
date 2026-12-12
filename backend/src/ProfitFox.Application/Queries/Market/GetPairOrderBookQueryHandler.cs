using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.Services.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The order book of a pair (change add-pair-order-book, design.md, decisions 3 and 4; spec pair-order-book «Источник
///     книги», «Стакан в ответе API»): the book now from the market-data service, kept 3 seconds for every page of the pair —
///     a read under way serves all who ask —, and the tab counted from it for the step asked. A share of MOEX has no book;
///     a read out of the time of the page, as a failure, is a failure of the service.
/// </summary>
internal sealed class GetPairOrderBookQueryHandler(ChartPairs pairs, IPairOrderBook book, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairOrderBookQuery, PairOrderBookInternal?>
{
    /// <summary>
    ///     How long the book of a pair is kept (spec «Источник книги»).
    /// </summary>
    public static readonly TimeSpan Keep = TimeSpan.FromSeconds(3);

    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public async Task<PairOrderBookInternal?> Handle(GetPairOrderBookQuery request, CancellationToken cancellationToken)
    {
        if (await pairs.Find(request.Symbol, cancellationToken) is not { } pair || pair.Exchange == Exchange.TInvest)
        {
            return null;
        }

        OrderBookNow now = await memory.Get($"order-book:{pair.Id}", Keep, () => Read(pair.Id, request.Symbol), brief: null, cancellationToken);
        return new PairOrderBookInternal(now, OrderBookTabs.Of(now, request.Step, lastHour: null));
    }

    private async Task<OrderBookNow> Read(string instrumentId, string symbol)
    {
        try
        {
            return await book.Now(instrumentId, CancellationToken.None, (reads ?? new PageReads(time)).Of(symbol));
        }
        catch (ReadTimedOutException exception)
        {
            throw new HistoryUnavailableException("The order book of the market-data service did not come within the limit of the page.", exception);
        }
    }
}
