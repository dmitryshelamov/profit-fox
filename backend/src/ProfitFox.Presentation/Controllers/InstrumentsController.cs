using MediatR;

using Microsoft.AspNetCore.Mvc;

using ProfitFox.Application.Contracts.MarketData;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Queries.MarketData;
using ProfitFox.Presentation.Contracts.Instruments;

namespace ProfitFox.Presentation.Controllers;

/// <summary>
///     <c>GET /api/instruments</c> (spec signal-preview «Список пар»): the pairs of the bench run, ordered by symbol.
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class InstrumentsController(ISender sender) : ControllerBase
{
    [HttpGet(Name = "ListInstruments")]
    [ProducesResponseType<InstrumentResponse[]>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<InstrumentResponse[]>> Get(CancellationToken cancellation)
    {
        try
        {
            IReadOnlyList<InstrumentInternal> instruments = await sender.Send(new GetInstrumentsQuery(), cancellation);
            return instruments.Select(instrument => new InstrumentResponse(instrument.Id, instrument.Symbol)).ToArray();
        }
        catch (HistoryUnavailableException exception)
        {
            return Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    /// <summary>
    ///     <c>GET /api/instruments/shares</c> (change add-moex-shares): whether the shares of MOEX are on, their default rates
    ///     and their set, for the form of a run.
    /// </summary>
    [HttpGet("shares", Name = "ListShares")]
    [ProducesResponseType<SharesResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<SharesResponse>> Shares(CancellationToken cancellation)
    {
        try
        {
            SharesInternal shares = await sender.Send(new GetSharesQuery(), cancellation);
            return new SharesResponse(
                shares.Enabled,
                shares.Costs.Fee,
                shares.Costs.ShortNightFee,
                [.. shares.Shares.Select(share => new ShareResponse(share.Id, share.Symbol, share.Share?.Name ?? ""))]);
        }
        catch (HistoryUnavailableException exception)
        {
            return Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
