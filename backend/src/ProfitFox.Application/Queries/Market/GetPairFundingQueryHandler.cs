using MediatR;

using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.Repositories;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     Change redesign-pair-page, group 7.
/// </summary>
internal sealed class GetPairFundingQueryHandler(ChartPairs pairs, IRecentHistory history, IMarketPairRepository snapshots, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairFundingQuery, PairFundingInternal?>
{
    public Task<PairFundingInternal?> Handle(GetPairFundingQuery request, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }
}
