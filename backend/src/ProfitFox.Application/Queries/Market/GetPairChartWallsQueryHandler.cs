using MediatR;

using ProfitFox.Application.Services.Market;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The walls of a page of the chart (change add-pair-order-book, design.md, decision 7).
/// </summary>
internal sealed class GetPairChartWallsQueryHandler(ChartPairs pairs, PairBookReads reads, TimeProvider time, AnswerMemory memory)
    : IRequestHandler<GetPairChartWallsQuery, PairChartWallsInternal?>
{
    public Task<PairChartWallsInternal?> Handle(GetPairChartWallsQuery request, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }
}
