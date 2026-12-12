using MediatR;

using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The map of the book of a page of the chart (change add-pair-order-book, design.md, decision 8).
/// </summary>
internal sealed class GetPairChartBookMapQueryHandler(ChartPairs pairs, IPairOrderBook book, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairChartBookMapQuery, PairChartBookMapInternal?>
{
    public Task<PairChartBookMapInternal?> Handle(GetPairChartBookMapQuery request, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }
}
