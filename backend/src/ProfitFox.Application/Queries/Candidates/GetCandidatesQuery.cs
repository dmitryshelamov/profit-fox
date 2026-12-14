using MediatR;

using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Lists;

namespace ProfitFox.Application.Queries.Candidates;

/// <summary>
///     A page of the journal of candidates (change add-idea-candidate-shadow, design.md, decision 5): one row an event of an
///     idea, the newest available first.
/// </summary>
public sealed record GetCandidatesQuery(CandidateListQuery Query) : IRequest<ListPage<CandidateRow>>;

internal sealed class GetCandidatesQueryHandler(ICandidateRepository candidates) : IRequestHandler<GetCandidatesQuery, ListPage<CandidateRow>>
{
    public Task<ListPage<CandidateRow>> Handle(GetCandidatesQuery request, CancellationToken cancellationToken)
    {
        return candidates.ListAsync(request.Query, cancellationToken);
    }
}
