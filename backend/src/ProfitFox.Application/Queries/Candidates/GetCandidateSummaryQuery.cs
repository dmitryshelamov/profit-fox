using MediatR;

using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Candidates;

namespace ProfitFox.Application.Queries.Candidates;

/// <summary>
///     The summary of the candidates of the choices with the state of the pilot and the versions of the rule the journal holds
///     (change add-idea-candidate-shadow, spec idea-candidate-shadow «Сводка с явными знаменателями»).
/// </summary>
public sealed record GetCandidateSummaryQuery(CandidateListQuery Query) : IRequest<CandidateSummaryInternal>;

public sealed record CandidateSummaryInternal(CandidatePilotState Pilot, IReadOnlyList<string> Versions, CandidateSummary Summary);

internal sealed class GetCandidateSummaryQueryHandler(ICandidateRepository candidates, ICandidateLeaseRepository lease)
    : IRequestHandler<GetCandidateSummaryQuery, CandidateSummaryInternal>
{
    public async Task<CandidateSummaryInternal> Handle(GetCandidateSummaryQuery request, CancellationToken cancellationToken)
    {
        return new CandidateSummaryInternal(
            await lease.StateAsync(cancellationToken),
            await candidates.VersionsAsync(cancellationToken),
            await candidates.SummaryAsync(request.Query, cancellationToken));
    }
}
