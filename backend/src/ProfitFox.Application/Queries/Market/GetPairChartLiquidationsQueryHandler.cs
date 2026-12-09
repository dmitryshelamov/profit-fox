using MediatR;

using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The liquidations of a page of the chart (change redesign-pair-page, spec pair-liquidations «Ликвидации по свечам»).
/// </summary>
internal sealed class GetPairChartLiquidationsQueryHandler(ChartPairs pairs, IRecentHistory history, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairChartLiquidationsQuery, PairChartLiquidationsInternal?>
{
    public Task<PairChartLiquidationsInternal?> Handle(GetPairChartLiquidationsQuery request, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }
}
