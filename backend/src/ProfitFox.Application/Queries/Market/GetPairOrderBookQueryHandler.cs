using MediatR;

using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The order book of a pair (change add-pair-order-book, spec pair-order-book «Источник книги»).
/// </summary>
internal sealed class GetPairOrderBookQueryHandler(ChartPairs pairs, IPairOrderBook book, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairOrderBookQuery, PairOrderBookInternal?>
{
    /// <summary>
    ///     How long the book of a pair is kept (spec «Источник книги»).
    /// </summary>
    public static readonly TimeSpan Keep = TimeSpan.FromSeconds(3);

    public Task<PairOrderBookInternal?> Handle(GetPairOrderBookQuery request, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }
}
