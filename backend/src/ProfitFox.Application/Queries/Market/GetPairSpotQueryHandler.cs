using MediatR;

using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.Repositories;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The tab «Спот и монета» of a pair: not counted yet.
/// </summary>
internal sealed class GetPairSpotQueryHandler(
    ChartPairs pairs,
    IInstrumentCatalog catalog,
    IMarketPairRepository market,
    IRecentHistory history,
    TimeProvider time,
    AnswerMemory memory,
    PageReads? reads = null) : IRequestHandler<GetPairSpotQuery, PairSpotInternal?>
{
    public static SpotLeader? LeaderOf(decimal? contractNet, decimal? contractTurnover, decimal? spotNet, decimal? spotTurnover)
    {
        throw new NotImplementedException();
    }

    public Task<PairSpotInternal?> Handle(GetPairSpotQuery request, CancellationToken cancellationToken)
    {
        _ = (pairs, catalog, market, history, time, memory, reads);
        throw new NotImplementedException();
    }
}
