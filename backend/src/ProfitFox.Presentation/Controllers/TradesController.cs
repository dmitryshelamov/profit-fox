using MediatR;

using Microsoft.AspNetCore.Mvc;

using ProfitFox.Application.Commands.Trades.AddToTrade;
using ProfitFox.Application.Commands.Trades.ChangeTradePlan;
using ProfitFox.Application.Commands.Trades.CloseTrade;
using ProfitFox.Application.Commands.Trades.DropTradeHandStop;
using ProfitFox.Application.Commands.Trades.MoveTradeEnd;
using ProfitFox.Application.Commands.Trades.OpenManualTrade;
using ProfitFox.Application.Commands.Trades.OpenTrade;
using ProfitFox.Application.Commands.Trades.ResolveTrade;
using ProfitFox.Application.Commands.Trades.SetTradeHandStop;
using ProfitFox.Application.Contracts.Trades;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Queries.Filters;
using ProfitFox.Application.Queries.Trades;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Presentation.Contracts.Errors;
using ProfitFox.Presentation.Contracts.Errors.Converters;
using ProfitFox.Presentation.Contracts.Trades;
using ProfitFox.Presentation.Contracts.Trades.Converters;

namespace ProfitFox.Presentation.Controllers;

/// <summary>
///     <c>/api/trades</c> (change take-idea-trades, design.md, decision 13; spec idea-trades): the count of an entry, the entry,
///     the lists of the open and the closed trades, one trade and its feed of events (change add-trade-events), «Сохранить срок» (change add-trade-window), «Закрыть по рынку»,
///     «Разобрана», what a new limit of the loss would do to the trades (change apply-loss-limit-to-open-trades), and the count
///     and the entry by hand without an idea (change add-manual-trades). A refused entry answers 422 with the checks that did not pass; a trade or an idea that is not there 404;
///     a trade its state does not allow 409; Bybit that did not answer 503 and another refusal of Bybit 502. The API reads
///     Bybit and sends no order: the trading Worker does.
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class TradesController(ISender sender) : ControllerBase
{
    [HttpPost("preview", Name = "PreviewEntry")]
    [ProducesResponseType<EntryPreviewResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<EntryPreviewResponse>> Preview(EntryRequest request, CancellationToken cancellation)
    {
        return await Answer<EntryPreviewResponse>(async () => TradeResponses.Of(await sender.Send(new PreviewEntryQuery(request.IdeaId, request.AccountId, request.Amount), cancellation)));
    }

    /// <summary>
    ///     What a limit of the loss of <paramref name="percent" /> would do to the trades waiting for their entry and open
    ///     (change apply-loss-limit-to-open-trades, design.md, decision 6): the trades whose stop would change, and which of
    ///     them would close by the market by the price now. A limit the rules of the settings refuse answers 422 at its field.
    /// </summary>
    [HttpGet("settings/loss-limit-preview", Name = "PreviewLossLimit")]
    [ProducesResponseType<IReadOnlyList<LossLimitPreviewResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<IReadOnlyList<LossLimitPreviewResponse>>> PreviewLossLimit([FromQuery] decimal percent, [FromQuery] string? exchange, CancellationToken cancellation)
    {
        // The set of Bybit without the exchange, as before (change take-moex-idea-trades, design.md, decision 20).
        Exchange known = Exchange.Bybit;
        if (exchange is not null && !Exchanges.TryParse(exchange, out known))
        {
            return Problem($"Биржи «{exchange}» нет: {Exchanges.Listed}.", statusCode: StatusCodes.Status404NotFound);
        }

        try
        {
            return (await sender.Send(new PreviewLossLimitQuery(percent, known), cancellation)).Select(TradeResponses.Of).ToList();
        }
        catch (TradeSettingsRequestException exception)
        {
            return UnprocessableEntity(new ErrorResponse([.. exception.Problems.Select(problem => new RequestError(problem.Code, problem.Reason) { Field = problem.Field })]));
        }
    }

    [HttpPost(Name = "OpenTrade")]
    [ProducesResponseType<TradeResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<EntryRefusedResponse>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<TradeResponse>> Open(EntryRequest request, CancellationToken cancellation)
    {
        return await Answer<TradeResponse>(async () =>
        {
            Trade trade = await sender.Send(new OpenTradeCommand(request.IdeaId, request.AccountId, request.Amount), cancellation);
            return CreatedAtRoute("GetTrade", new { id = trade.Id }, TradeResponses.Of(trade));
        });
    }

    /// <summary>
    ///     The count of an entry by hand without an idea for its window (change add-manual-trades, design.md, decision 3): as the
    ///     count of an entry by an idea, without the numbers of an idea. A pair Bybit does not know answers 404, a side that is
    ///     neither <c>long</c> nor <c>short</c> 422 with the check <c>side</c>.
    /// </summary>
    [HttpPost("manual/preview", Name = "PreviewManualEntry")]
    [ProducesResponseType<EntryPreviewResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<EntryRefusedResponse>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<EntryPreviewResponse>> PreviewManual(ManualEntryRequest request, CancellationToken cancellation)
    {
        if (Side(request.Side) is not { } side)
        {
            return SideRefused();
        }

        if (!Representable(request.Until))
        {
            return UntilRefused();
        }

        return await Answer<EntryPreviewResponse>(async () =>
            TradeResponses.Of(await sender.Send(new PreviewManualEntryQuery(request.Symbol, side, request.AccountId, request.Amount, request.Stop, request.Target, Moment(request.Until)), cancellation)));
    }

    /// <summary>
    ///     The entry by hand without an idea from the page of a pair (change add-manual-trades, design.md, decision 3): the same
    ///     answers as the entry by an idea; a side that is neither <c>long</c> nor <c>short</c> answers 422 with the check
    ///     <c>side</c>.
    /// </summary>
    [HttpPost("manual", Name = "OpenManualTrade")]
    [ProducesResponseType<TradeResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<EntryRefusedResponse>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<TradeResponse>> OpenManual(ManualEntryRequest request, CancellationToken cancellation)
    {
        if (Side(request.Side) is not { } side)
        {
            return SideRefused();
        }

        if (!Representable(request.Until))
        {
            return UntilRefused();
        }

        return await Answer<TradeResponse>(async () =>
        {
            Trade trade = await sender.Send(new OpenManualTradeCommand(request.Symbol, side, request.AccountId, request.Amount, request.Stop, request.Target, Moment(request.Until)), cancellation);
            return CreatedAtRoute("GetTrade", new { id = trade.Id }, TradeResponses.Of(trade));
        });
    }

    private static TradeSide? Side(string side)
    {
        return side switch
        {
            "long" => TradeSide.Long,
            "short" => TradeSide.Short,
            _ => null
        };
    }

    private UnprocessableEntityObjectResult SideRefused()
    {
        return UnprocessableEntity(new EntryRefusedResponse([new EntryCheckResponse("side", false, "Сторона сделки — long или short")]));
    }

    private const string UntilOutOfRange = "Срок — момент в миллисекундах между 0001 и 9999 годом.";

    // The milliseconds a moment can be made of: outside them DateTimeOffset.FromUnixTimeMilliseconds throws (review of change
    // add-manual-trades).
    private static bool Representable(long? milliseconds)
    {
        return milliseconds is null || (milliseconds >= DateTimeOffset.MinValue.ToUnixTimeMilliseconds() && milliseconds <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds());
    }

    private UnprocessableEntityObjectResult UntilRefused()
    {
        return UnprocessableEntity(new EntryRefusedResponse([new EntryCheckResponse("until", false, UntilOutOfRange)]));
    }

    private static DateTimeOffset? Moment(long? milliseconds)
    {
        return milliseconds is { } moment ? DateTimeOffset.FromUnixTimeMilliseconds(moment) : null;
    }

    /// <param name="state"><c>open</c> (by default) or <c>closed</c>.</param>
    /// <param name="sort">A column of the list: the click from the newest for the open, the exit for the closed by default.</param>
    /// <param name="direction"><c>asc</c> or <c>desc</c>.</param>
    /// <param name="page">The page, from 1.</param>
    /// <param name="pageSize">50, 100 or 200.</param>
    /// <param name="symbol">Only the trades of this pair (change add-manual-trades, design.md, decision 5).</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet(Name = "ListTrades")]
    [ProducesResponseType<TradePageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TradePageResponse>> List(
        [FromQuery] string? state,
        [FromQuery] string? sort,
        [FromQuery] string? direction,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        [FromQuery] string? symbol,
        CancellationToken cancellation)
    {
        if (state is not (null or "open" or "closed"))
        {
            return UnprocessableEntity(new ErrorResponse([new RequestError("InvalidState", "state — open или closed") { Field = "state" }]));
        }

        return await Answer<TradePageResponse>(async () =>
        {
            TradeListResult result = await sender.Send(new GetTradesQuery(state != "closed", new ListRequest(sort, direction, page, pageSize), string.IsNullOrEmpty(symbol) ? null : symbol), cancellation);
            return new TradePageResponse(
                [.. result.Page.Items.Select(item => TradeResponses.Of(item))],
                result.Page.Total,
                result.Page.Page,
                result.Page.PageSize,
                result.Open,
                result.Closed,
                decimal.Round(result.ClosedResult, 2),
                decimal.Round(result.ClosedFees, 2),
                decimal.Round(result.OpenUnrealised, 2),
                decimal.Round(result.Shares.ClosedResult, 2),
                decimal.Round(result.Shares.ClosedFees, 2),
                decimal.Round(result.Shares.OpenUnrealised, 2),
                result.SessionOpen,
                result.Opens?.ToUnixTimeMilliseconds());
        });
    }

    /// <summary>
    ///     The count of an add to this open trade for its window and the row of «Сделки» (change add-to-trade, design.md,
    ///     decision 9): the whole count with every check, passed or not. A trade that is not there answers 404.
    /// </summary>
    [HttpPost("{id:guid}/add/preview", Name = "PreviewAdd")]
    [ProducesResponseType<AddPreviewResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<AddPreviewResponse>> PreviewAdd(Guid id, AddRequest request, CancellationToken cancellation)
    {
        return await Answer<AddPreviewResponse>(async () => TradeResponses.Of(await sender.Send(new PreviewAddQuery(id, request.Amount), cancellation)));
    }

    /// <summary>
    ///     «Добавить по рынку» (change add-to-trade, design.md, decision 9): the add to this open trade is written with every check
    ///     made anew, and the trading Worker sends it; the answer is the window of the trade. A trade that is not there answers
    ///     404; a check that did not pass 409 with the checks that did not pass.
    /// </summary>
    [HttpPost("{id:guid}/add", Name = "AddToTrade")]
    [ProducesResponseType<TradeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<EntryRefusedResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<TradeResponse>> Add(Guid id, AddRequest request, CancellationToken cancellation)
    {
        return await Answer<TradeResponse>(async () =>
        {
            try
            {
                await sender.Send(new AddToTradeCommand(id, request.Amount), cancellation);
            }
            catch (TradeEntryRefusedException exception)
            {
                return Conflict(new EntryRefusedResponse([.. exception.Failed.Select(TradeResponses.Of)]));
            }

            return await Window(id, cancellation);
        });
    }

    [HttpGet("{id:guid}", Name = "GetTrade")]
    [ProducesResponseType<TradeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TradeResponse>> Get(Guid id, CancellationToken cancellation)
    {
        return await Answer<TradeResponse>(async () => await Window(id, cancellation));
    }

    /// <summary>
    ///     The feed of events of the trade for its window (change add-trade-events, design.md, decision 3): its click, orders,
    ///     fills, payments of funding and close, oldest first, with the fees and the funding over them.
    /// </summary>
    [HttpGet("{id:guid}/events", Name = "GetTradeEvents")]
    [ProducesResponseType<TradeEventsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TradeEventsResponse>> Events(Guid id, CancellationToken cancellation)
    {
        return await Answer<TradeEventsResponse>(async () => TradeResponses.Of(await sender.Send(new GetTradeEventsQuery(id), cancellation)));
    }

    /// <summary>
    ///     «Сохранить стоп» (change hand-stop-over-loss-limit, design.md, decision 6): the stop of this open trade set by hand,
    ///     as typed; the trading Worker puts it on Bybit. A refusal answers 409 with its text.
    /// </summary>
    [HttpPut("{id:guid}/stop", Name = "SetTradeHandStop")]
    [ProducesResponseType<TradeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<TradeResponse>> SetHandStop(Guid id, SetTradeHandStopRequest request, CancellationToken cancellation)
    {
        return await Answer<TradeResponse>(async () =>
        {
            await sender.Send(new SetTradeHandStopCommand(id, request.Stop), cancellation);
            return await Window(id, cancellation);
        });
    }

    /// <summary>
    ///     «Вернуть к риску» (change hand-stop-over-loss-limit, design.md, decisions 4 and 6): the stop set by hand of this open
    ///     trade goes back to the stop of its idea and the limit of the loss now; the trading Worker puts it on Bybit. A trade
    ///     without a stop by hand, not open, or whose new stop the price has passed answers 409 with the refusal.
    /// </summary>
    [HttpDelete("{id:guid}/stop", Name = "DropTradeHandStop")]
    [ProducesResponseType<TradeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<TradeResponse>> DropHandStop(Guid id, CancellationToken cancellation)
    {
        return await Answer<TradeResponse>(async () =>
        {
            await sender.Send(new DropTradeHandStopCommand(id), cancellation);
            return await Window(id, cancellation);
        });
    }

    /// <summary>
    ///     «Сохранить план» (change edit-trade-stop-and-plan, design.md, decision 9): the levels and the trailing stop of this
    ///     open trade. A state that refuses answers 409; a refused plan answers 422 with each problem at its row or field.
    /// </summary>
    [HttpPut("{id:guid}/plan", Name = "ChangeTradePlan")]
    [ProducesResponseType<TradeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TradeResponse>> ChangePlan(Guid id, ChangeTradePlanRequest request, CancellationToken cancellation)
    {
        try
        {
            return await Answer<TradeResponse>(async () =>
            {
                await sender.Send(new ChangeTradePlanCommand(id, [.. request.Levels.Select(level => new ProfitLevel(level.Trigger, level.Share))], request.TrailingTrigger, request.TrailingDistance), cancellation);
                return await Window(id, cancellation);
            });
        }
        catch (TradeSettingsRequestException exception)
        {
            return UnprocessableEntity(new ErrorResponse([.. exception.Problems.Select(problem => new RequestError(problem.Code, problem.Reason) { Field = problem.Field })]));
        }
    }

    // The trade as its window shows it: its row of the list and the price of the limit of the loss now.
    private async Task<TradeResponse> Window(Guid id, CancellationToken cancellation)
    {
        TradeWindowInternal window = await sender.Send(new GetTradeQuery(id), cancellation);
        return TradeResponses.Of(window.Item, window.LimitStop, window.Breakeven);
    }

    // The longest duration of a trade on a share in trading time, a year of minutes.
    private const long MaxTradingAfterMinutes = 525600;

    /// <summary>
    ///     «Сохранить срок» (change add-trade-window, design.md, decision 5): the end of an open trade on Bybit moves earlier or
    ///     later than the end of its idea, not nearer than a minute from now. The end of an open trade on a share is its
    ///     duration in trading time from the moment of its idea, in minutes, not less than a minute of trading time from now;
    ///     the answer is its window (change edit-share-trade-stop-and-end, design.md, decision 4). The form of the other
    ///     exchange, or a duration not in 1–525600 minutes, answers 400, a refusal 409 with its text.
    /// </summary>
    [HttpPut("{id:guid}/until", Name = "MoveTradeEnd")]
    [ProducesResponseType<TradeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TradeResponse>> MoveEnd(Guid id, MoveTradeEndRequest request, CancellationToken cancellation)
    {
        // More than none and not more than a year of minutes: a bigger duration would overflow the time (review of change
        // edit-share-trade-stop-and-end, round 1).
        if (request.TradingAfter is < 1 or > MaxTradingAfterMinutes)
        {
            return Problem($"Срок сделки по акции — от 1 до {MaxTradingAfterMinutes} минут торгового времени.", statusCode: StatusCodes.Status400BadRequest);
        }

        // «Без срока» takes the end away; an end given with it is not a request (change add-manual-trades, design.md, decision 4).
        bool clear = request.Clear == true;
        if (clear && (request.Until is not null || request.TradingAfter is not null))
        {
            return UnprocessableEntity(new ErrorResponse([new RequestError("EndAndClear", "Срок задают или убирают: until и clear вместе не принимаются.") { Field = "clear" }]));
        }

        if (!Representable(request.Until))
        {
            return UnprocessableEntity(new ErrorResponse([new RequestError("UntilOutOfRange", UntilOutOfRange) { Field = "until" }]));
        }

        DateTimeOffset? until = Moment(request.Until);
        TimeSpan? after = request.TradingAfter is { } minutes ? TimeSpan.FromMinutes(minutes) : null;
        try
        {
            return await Answer<TradeResponse>(async () =>
            {
                Trade trade = await sender.Send(new MoveTradeEndCommand(id, until, after, clear), cancellation);
                return trade.OnShare ? await Window(id, cancellation) : TradeResponses.Of(trade);
            });
        }
        catch (TradeRequestException exception)
        {
            return Problem(exception.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>
    ///     «Закрыть по рынку»: the close order is written, and the trading Worker sends it.
    /// </summary>
    [HttpPost("{id:guid}/close", Name = "CloseTrade")]
    [ProducesResponseType<TradeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<TradeResponse>> Close(Guid id, CancellationToken cancellation)
    {
        return await Answer<TradeResponse>(async () => TradeResponses.Of(await sender.Send(new CloseTradeCommand(id), cancellation)));
    }

    /// <summary>
    ///     «Разобрана»: a trade in «Ошибка» whose position is gone at Bybit is closed «на бирже». A refusal answers 409; when the
    ///     check is impossible — Bybit no longer takes the key or the secret does not read — the problem has the extension
    ///     <c>canSkipCheck</c>, and the owner confirms the position on Bybit closed with <paramref name="unchecked" />.
    /// </summary>
    /// <param name="id">The trade.</param>
    /// <param name="unchecked">The owner confirms the position on Bybit is closed; taken only when the check is impossible.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpPost("{id:guid}/resolve", Name = "ResolveTrade")]
    [ProducesResponseType<TradeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<TradeResponse>> Resolve(Guid id, [FromQuery] bool? @unchecked, CancellationToken cancellation)
    {
        try
        {
            return await Answer<TradeResponse>(async () => TradeResponses.Of(await sender.Send(new ResolveTradeCommand(id, @unchecked == true), cancellation)));
        }
        catch (TradeUncheckedException exception)
        {
            ProblemDetails problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, StatusCodes.Status409Conflict, detail: exception.Message);
            problem.Extensions["canSkipCheck"] = true;
            return Conflict(problem);
        }
    }

    private async Task<ActionResult<T>> Answer<T>(Func<Task<ActionResult<T>>> act)
    {
        try
        {
            return await act();
        }
        catch (TradeEntryRefusedException exception)
        {
            return UnprocessableEntity(new EntryRefusedResponse([.. exception.Failed.Select(TradeResponses.Of)]));
        }
        catch (IdeasRequestException exception)
        {
            return UnprocessableEntity(new ErrorResponse([.. exception.Errors.Select(RequestErrors.Of)]));
        }
        catch (TradeConflictException exception)
        {
            return Problem(exception.Message, statusCode: StatusCodes.Status409Conflict);
        }
        catch (KeyNotFoundException exception)
        {
            return Problem(exception.Message, statusCode: StatusCodes.Status404NotFound);
        }
        catch (ExchangeUnavailableException)
        {
            return Problem("Bybit не отвечает: попробуйте ещё раз позже.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (SecretUnreadableException)
        {
            return Problem("Секрет аккаунта не читается: удалите аккаунт и добавьте его заново.", statusCode: StatusCodes.Status409Conflict);
        }
        catch (ExchangeException exception)
        {
            return Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    private async Task<ActionResult<T>> Answer<T>(Func<Task<T>> act)
    {
        return await Answer<T>(async () => (ActionResult<T>)await act());
    }
}
