using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Market;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The events of the pump of a pair, the latest first, at most <see cref="GetPairPumpsQueryHandler.Limit" /> (change
///     add-pump-events, spec pump-events «События пары»); null for a pair outside the set, looked up as the chart looks it up.
/// </summary>
public sealed record GetPairPumpsQuery(string Symbol) : IRequest<IReadOnlyList<PumpEvent>?>;

internal sealed class GetPairPumpsQueryHandler(ChartPairs pairs, IPumpEventRepository events) : IRequestHandler<GetPairPumpsQuery, IReadOnlyList<PumpEvent>?>
{
    /// <summary>
    ///     How many events of a pair are answered at most.
    /// </summary>
    public const int Limit = 200;

    /// <exception cref="HistoryUnavailableException">The catalog of pairs did not answer.</exception>
    public async Task<IReadOnlyList<PumpEvent>?> Handle(GetPairPumpsQuery request, CancellationToken cancellationToken)
    {
        return await pairs.Find(request.Symbol, cancellationToken) is null ? null : await events.ListAsync(request.Symbol, Limit, cancellationToken);
    }
}