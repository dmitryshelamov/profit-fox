using MediatR;

using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The liquidations of a pair (change redesign-pair-page, spec pair-liquidations «Ликвидации в окне»).
/// </summary>
internal sealed class GetPairLiquidationsQueryHandler(ChartPairs pairs, IRecentHistory history, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairLiquidationsQuery, PairLiquidationsInternal?>
{
    /// <summary>
    ///     How long the answer of a pair is kept (design.md, decision 6).
    /// </summary>
    public static readonly TimeSpan Keep = TimeSpan.FromSeconds(10);

    public Task<PairLiquidationsInternal?> Handle(GetPairLiquidationsQuery request, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }
}
