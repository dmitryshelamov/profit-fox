using MediatR;

using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The key levels and «Индикаторы сейчас» of a pair (change redesign-pair-page, design.md, decision 9): not counted yet.
/// </summary>
internal sealed class GetPairIndicatorsQueryHandler(
    ChartPairs pairs,
    IRecentHistory history,
    TimeProvider time,
    AnswerMemory memory,
    PageReads? reads = null,
    ITradingCalendarProvider? calendars = null) : IRequestHandler<GetPairIndicatorsQuery, PairIndicatorsInternal?>
{
    public Task<PairIndicatorsInternal?> Handle(GetPairIndicatorsQuery request, CancellationToken cancellationToken)
    {
        _ = (pairs, history, time, memory, reads, calendars);
        throw new NotImplementedException();
    }
}
