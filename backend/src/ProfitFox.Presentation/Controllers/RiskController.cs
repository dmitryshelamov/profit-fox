using MediatR;

using Microsoft.AspNetCore.Mvc;

using ProfitFox.Application.Commands.Trades.LiftHalt;
using ProfitFox.Application.Commands.Trades.SaveTradeSettings;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Queries.Trades;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Presentation.Contracts.Errors;
using ProfitFox.Presentation.Contracts.Trades;
using ProfitFox.Presentation.Contracts.Trades.Converters;

namespace ProfitFox.Presentation.Controllers;

/// <summary>
///     The settings of the risk, its state and the ban of the emergency stop of one exchange (change take-moex-idea-trades,
///     design.md, decision 9): <c>bybit</c> or <c>tinvest</c> in the address; another name is not found.
/// </summary>
[ApiController]
[Route("api/[controller]/{exchange}")]
public class RiskController(ISender sender) : ControllerBase
{
    [HttpGet("state", Name = "GetRiskState")]
    [ProducesResponseType<RiskStateResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RiskStateResponse>> State(string exchange, CancellationToken cancellation)
    {
        if (!Exchanges.TryParse(exchange, out Exchange known))
        {
            return Unknown(exchange);
        }

        return TradeResponses.Of(await sender.Send(new GetRiskStateQuery(known), cancellation));
    }

    [HttpGet("settings", Name = "GetRiskSettings")]
    [ProducesResponseType<TradeSettingsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TradeSettingsResponse>> Settings(string exchange, CancellationToken cancellation)
    {
        if (!Exchanges.TryParse(exchange, out Exchange known))
        {
            return Unknown(exchange);
        }

        return TradeResponses.Of(await sender.Send(new GetTradeSettingsQuery(known), cancellation));
    }

    [HttpPut("settings", Name = "SaveRiskSettings")]
    [ProducesResponseType<TradeSettingsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TradeSettingsResponse>> Save(string exchange, TradeSettingsRequest request, CancellationToken cancellation)
    {
        if (!Exchanges.TryParse(exchange, out Exchange known))
        {
            return Unknown(exchange);
        }

        try
        {
            TradeSettings saved = await sender.Send(new SaveTradeSettingsCommand(TradeResponses.Of(request), known), cancellation);
            return TradeResponses.Of(saved);
        }
        catch (TradeSettingsRequestException exception)
        {
            return UnprocessableEntity(new ErrorResponse([.. exception.Problems.Select(problem => new RequestError(problem.Code, problem.Reason) { Field = problem.Field })]));
        }
    }

    [HttpPost("halt/lift", Name = "LiftHalt")]
    [ProducesResponseType<HaltResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<HaltResponse>> Lift(string exchange, CancellationToken cancellation)
    {
        if (!Exchanges.TryParse(exchange, out Exchange known))
        {
            return Unknown(exchange);
        }

        try
        {
            return TradeResponses.Of(await sender.Send(new LiftHaltCommand(known), cancellation), []);
        }
        catch (TradeConflictException exception)
        {
            return Problem(exception.Message, statusCode: StatusCodes.Status409Conflict);
        }
    }

    /// <summary>
    ///     The rate of the fee the broker names now, beside the field of the set of T-Invest (change take-moex-idea-trades,
    ///     design.md, decision 18): nothing is placed and nothing is saved. Of T-Invest only.
    /// </summary>
    [HttpPost("fee-probe", Name = "ProbeFee")]
    [ProducesResponseType<FeeProbeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FeeProbeResponse>> ProbeFee(string exchange, CancellationToken cancellation)
    {
        if (!Exchanges.TryParse(exchange, out Exchange known) || known != Exchange.TInvest)
        {
            return Unknown(exchange);
        }

        FeeProbeInternal probe = await sender.Send(new ProbeFeeQuery(), cancellation);
        return new FeeProbeResponse(probe.Percent, probe.Saved, probe.Differs, probe.Problem);
    }

    private ObjectResult Unknown(string exchange)
    {
        return Problem($"Биржи «{exchange}» нет: {Exchanges.Listed}.", statusCode: StatusCodes.Status404NotFound);
    }
}
