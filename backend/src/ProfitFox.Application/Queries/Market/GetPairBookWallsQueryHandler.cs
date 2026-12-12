using MediatR;

using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     A page of the history of walls of a pair (change add-pair-order-book, design.md, decision 4).
/// </summary>
internal sealed class GetPairBookWallsQueryHandler(ChartPairs pairs, IPairOrderBook book, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairBookWallsQuery, PairBookWallsInternal?>
{
    public Task<PairBookWallsInternal?> Handle(GetPairBookWallsQuery request, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }
}
