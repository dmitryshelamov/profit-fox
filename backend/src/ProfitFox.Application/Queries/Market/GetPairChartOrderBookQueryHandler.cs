using MediatR;

using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The book of a page of the chart (change add-pair-order-book, design.md, decision 4).
/// </summary>
internal sealed class GetPairChartOrderBookQueryHandler(ChartPairs pairs, IPairOrderBook book, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairChartOrderBookQuery, PairChartOrderBookInternal?>
{
    public Task<PairChartOrderBookInternal?> Handle(GetPairChartOrderBookQuery request, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }
}
