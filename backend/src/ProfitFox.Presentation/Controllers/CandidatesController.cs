using MediatR;

using Microsoft.AspNetCore.Mvc;

using ProfitFox.Application.Queries.Candidates;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Presentation.Contracts.Candidates;
using ProfitFox.Presentation.Contracts.Candidates.Converters;
using ProfitFox.Presentation.Contracts.Errors;

namespace ProfitFox.Presentation.Controllers;

/// <summary>
///     <c>/api/ideas/candidates</c> (change add-idea-candidate-shadow, design.md, decision 5): the journal of the shadow
///     selection of Bybit a page at a time and its summary, read only; every attempt and position there is virtual. A wrong
///     side, state, page or interval answers 422 with the field.
/// </summary>
[ApiController]
[Route("api/ideas/candidates")]
public class CandidatesController(ISender sender) : ControllerBase
{
    private static readonly int[] PageSizes = [50, 100, 200];

    /// <param name="from">The start of the interval of the time the ideas became available, in milliseconds UTC.</param>
    /// <param name="to">The end of the interval, not included, in milliseconds UTC.</param>
    /// <param name="version">The version of the rule.</param>
    /// <param name="strategyId">The id of a strategy.</param>
    /// <param name="strategyVersion">The version of the strategy.</param>
    /// <param name="timeframe">A timeframe such as <c>4h</c>.</param>
    /// <param name="side"><c>long</c> or <c>short</c>.</param>
    /// <param name="state">
    ///     <c>pending</c>, <c>rejected</c>, <c>waiting</c>, <c>open</c>, <c>closed</c>, <c>unfilled</c> or <c>insufficient</c>.
    /// </param>
    /// <param name="page">The page, from 1.</param>
    /// <param name="pageSize">50, 100 or 200.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet(Name = "ListCandidates")]
    [ProducesResponseType<CandidatePageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<CandidatePageResponse>> List(
        [FromQuery] long? from,
        [FromQuery] long? to,
        [FromQuery] string? version,
        [FromQuery] Guid? strategyId,
        [FromQuery] int? strategyVersion,
        [FromQuery] string? timeframe,
        [FromQuery] string? side,
        [FromQuery] string? state,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellation)
    {
        (CandidateListQuery? query, List<RequestError> errors) = Query(from, to, version, strategyId, strategyVersion, timeframe, side, state, page, pageSize);
        if (query is null)
        {
            return UnprocessableEntity(new ErrorResponse(errors));
        }

        return CandidateResponses.Of(await sender.Send(new GetCandidatesQuery(query), cancellation));
    }

    /// <summary>
    ///     The funnel of the selection with its denominators, by version of the rule and by strategy version, timeframe and
    ///     side, the reasons, and the state of the pilot; the choices of the journal but the state.
    /// </summary>
    [HttpGet("summary", Name = "SummarizeCandidates")]
    [ProducesResponseType<CandidateSummaryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<CandidateSummaryResponse>> Summary(
        [FromQuery] long? from,
        [FromQuery] long? to,
        [FromQuery] string? version,
        [FromQuery] Guid? strategyId,
        [FromQuery] int? strategyVersion,
        [FromQuery] string? timeframe,
        [FromQuery] string? side,
        CancellationToken cancellation)
    {
        (CandidateListQuery? query, List<RequestError> errors) = Query(from, to, version, strategyId, strategyVersion, timeframe, side, null, null, null);
        if (query is null)
        {
            return UnprocessableEntity(new ErrorResponse(errors));
        }

        return CandidateResponses.Of(await sender.Send(new GetCandidateSummaryQuery(query), cancellation));
    }

    private static (CandidateListQuery? Query, List<RequestError> Errors) Query(
        long? from,
        long? to,
        string? version,
        Guid? strategyId,
        int? strategyVersion,
        string? timeframe,
        string? side,
        string? state,
        int? page,
        int? pageSize)
    {
        List<RequestError> errors = [];
        EntrySide? chosenSide = side switch
        {
            null or "" => null,
            "long" => EntrySide.Long,
            "short" => EntrySide.Short,
            _ => Error<EntrySide>(errors, "side", "Сторона — long или short")
        };
        CandidateRowState? chosenState = state switch
        {
            null or "" => null,
            "pending" => CandidateRowState.Pending,
            "rejected" => CandidateRowState.Rejected,
            "waiting" => CandidateRowState.Waiting,
            "open" => CandidateRowState.Open,
            "closed" => CandidateRowState.Closed,
            "unfilled" => CandidateRowState.Unfilled,
            "insufficient" => CandidateRowState.Insufficient,
            _ => Error<CandidateRowState>(errors, "state", "Состояние — pending, rejected, waiting, open, closed, unfilled или insufficient")
        };
        if (page is < 1)
        {
            errors.Add(new RequestError("page", "Страница — от 1") { Field = "page" });
        }

        if (pageSize is { } size && !PageSizes.Contains(size))
        {
            errors.Add(new RequestError("pageSize", "Строк на странице — 50, 100 или 200") { Field = "pageSize" });
        }

        if (from is { } start && to is { } end && end <= start)
        {
            errors.Add(new RequestError("interval", "Конец интервала позже начала") { Field = "to" });
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        return (new CandidateListQuery
        {
            From = from is { } fromMs ? DateTimeOffset.FromUnixTimeMilliseconds(fromMs) : null,
            To = to is { } toMs ? DateTimeOffset.FromUnixTimeMilliseconds(toMs) : null,
            Version = string.IsNullOrWhiteSpace(version) ? null : version.Trim(),
            StrategyId = strategyId,
            StrategyVersion = strategyVersion,
            Timeframe = string.IsNullOrWhiteSpace(timeframe) ? null : timeframe.Trim(),
            Side = chosenSide,
            State = chosenState,
            Page = page ?? 1,
            PageSize = pageSize ?? 50
        }, errors);
    }

    private static T? Error<T>(List<RequestError> errors, string field, string reason)
        where T : struct
    {
        errors.Add(new RequestError(field, reason) { Field = field });
        return null;
    }
}
