using System.Text.Json;

using MediatR;

using Microsoft.AspNetCore.Mvc;

using ProfitFox.Application.Commands.Market.SavePumpSettings;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Queries.Filters;
using ProfitFox.Application.Queries.Ideas;
using ProfitFox.Application.Queries.Market;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.Lists.Enums;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Presentation.Contracts.Errors;
using ProfitFox.Presentation.Contracts.Errors.Converters;
using ProfitFox.Presentation.Contracts.Ideas;
using ProfitFox.Presentation.Contracts.Ideas.Converters;
using ProfitFox.Presentation.Contracts.Market;
using ProfitFox.Presentation.Contracts.Market.Converters;
using ProfitFox.Presentation.Logging;

namespace ProfitFox.Presentation.Controllers;

/// <summary>
///     <c>/api/market</c> (change add-ideas-and-market, spec market-overview): the snapshot of the pairs a page at a time,
///     the page of a pair with its chart, its live candle as a stream and its ideas. A pair outside the set is not found.
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class MarketController(ISender sender, LiveCandleHub live, ChartPairs pairs, ILogger<MarketController> logger, MarketDataJournal journal, AnswerMemory memory) : ControllerBase
{
    /// <summary>
    ///     What the page reads when the market-data service does not answer (change redesign-pair-page, defect 3b of the
    ///     stand): the text of the exception stays in the journal.
    /// </summary>
    public const string ServiceDown = "Сервис данных не отвечает";

    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

    /// <param name="sort">A column of the market; the turnover of 24 hours from the largest by default.</param>
    /// <param name="direction"><c>asc</c> or <c>desc</c>.</param>
    /// <param name="page">The page, from 1.</param>
    /// <param name="pageSize">50, 100 or 200.</param>
    /// <param name="search">A part of the symbol.</param>
    /// <param name="ideasOnly">Only pairs with an open idea.</param>
    /// <param name="strategy">The strategy of an open idea.</param>
    /// <param name="timeframe">The timeframe of an open idea.</param>
    /// <param name="filter">A saved filter of «Рынок».</param>
    /// <param name="kind">The kind of the pair: <c>crypto</c>, <c>stock</c> or <c>moex</c> for the shares of MOEX; every kind when not given.</param>
    /// <param name="pumpsOnly">Only pairs with an event of the pump not older than the showing of the settings of the pump.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet("pairs", Name = "ListMarketPairs")]
    [ProducesResponseType<MarketPageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<MarketPageResponse>> List(
        [FromQuery] string? sort,
        [FromQuery] string? direction,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        [FromQuery] string? search,
        [FromQuery] bool? ideasOnly,
        [FromQuery] string? strategy,
        [FromQuery] string? timeframe,
        [FromQuery] Guid? filter,
        [FromQuery] string? kind,
        [FromQuery] bool? pumpsOnly,
        CancellationToken cancellation)
    {
        var query = new GetMarketPairsQuery(new ListRequest(sort, direction, page, pageSize, filter), search, ideasOnly == true, strategy, timeframe, kind, pumpsOnly == true);
        return await Answer<MarketPageResponse>(async () => MarketResponses.Of(await sender.Send(query, cancellation)));
    }

    [HttpGet("pairs/{symbol}", Name = "GetMarketPair")]
    [ProducesResponseType<MarketPairResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<MarketPairResponse>> Get(string symbol, CancellationToken cancellation)
    {
        return await Read<MarketPairResponse>(async () => await sender.Send(new GetMarketPairQuery(symbol), cancellation) is { } pair ? MarketResponses.Of(pair) : null, symbol);
    }

    /// <summary>
    ///     The ideas of the pair, open and closed, from the newest by default (spec market-overview «Идеи пары»). For the
    ///     chart (task 18.22): <paramref name="from" /> and <paramref name="to" /> — milliseconds since 1970 — give the ideas
    ///     that touch the window, and <paramref name="idea" /> gives the page that idea is on instead of
    ///     <paramref name="page" />.
    /// </summary>
    [HttpGet("pairs/{symbol}/ideas", Name = "ListPairIdeas")]
    [ProducesResponseType<IdeaPageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<IdeaPageResponse>> Ideas(
        string symbol,
        [FromQuery] string? sort,
        [FromQuery] string? direction,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        [FromQuery] string? strategy,
        [FromQuery] string? timeframe,
        [FromQuery] string? side,
        [FromQuery] string? label,
        [FromQuery] string? state,
        [FromQuery] long? from,
        [FromQuery] long? to,
        [FromQuery] Guid? idea,
        CancellationToken cancellation)
    {
        var query = new GetIdeasQuery(
            IdeaListKind.Pair,
            new ListRequest(sort, direction, page, pageSize),
            Symbol: symbol,
            Strategy: strategy,
            Timeframe: timeframe,
            Side: side,
            Label: label,
            State: state,
            From: from is { } start ? DateTimeOffset.FromUnixTimeMilliseconds(start) : null,
            To: to is { } end ? DateTimeOffset.FromUnixTimeMilliseconds(end) : null,
            Around: idea);
        return await Answer<IdeaPageResponse>(async () => IdeaResponses.Of(await sender.Send(query, cancellation)));
    }

    /// <summary>
    ///     The events of the pump of the pair, the latest first, at most 200 (change add-pump-events, spec pump-events «События
    ///     пары»); the pair is looked up as the chart looks it up, and one outside the set is not found.
    /// </summary>
    [HttpGet("pairs/{symbol}/pumps", Name = "ListPairPumps")]
    [ProducesResponseType<IReadOnlyList<PumpEventResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<IReadOnlyList<PumpEventResponse>>> Pumps(string symbol, CancellationToken cancellation)
    {
        return await Read<IReadOnlyList<PumpEventResponse>>(async () => await sender.Send(new GetPairPumpsQuery(symbol), cancellation) is { } events ? (IReadOnlyList<PumpEventResponse>)events.Select(MarketResponses.Of).ToList() : null, symbol);
    }

    /// <summary>
    ///     The settings of the pump (change add-pump-events, spec pump-events «Настройки пампа»); before the first save, the
    ///     defaults.
    /// </summary>
    [HttpGet("pump-settings", Name = "GetPumpSettings")]
    [ProducesResponseType<PumpSettingsResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PumpSettingsResponse>> PumpSettings(CancellationToken cancellation)
    {
        return MarketResponses.Of(await sender.Send(new GetPumpSettingsQuery(), cancellation));
    }

    /// <summary>
    ///     Saves the settings of the pump in place of those before: the scanner takes them for the next minutes, the events
    ///     already raised stay. A value out of its bounds is 422 at its field, and nothing is saved.
    /// </summary>
    [HttpPut("pump-settings", Name = "SavePumpSettings")]
    [ProducesResponseType<PumpSettingsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<PumpSettingsResponse>> SavePumpSettings(PumpSettingsRequest request, CancellationToken cancellation)
    {
        try
        {
            return MarketResponses.Of(await sender.Send(new SavePumpSettingsCommand(MarketResponses.Of(request)), cancellation));
        }
        catch (PumpSettingsRequestException exception)
        {
            return UnprocessableEntity(new ErrorResponse([.. exception.Problems.Select(problem => new RequestError(problem.Code, problem.Reason) { Field = problem.Field })]));
        }
    }

    /// <summary>
    ///     A page of 500 closed candles of the timeframe before <paramref name="before" /> — up to now when not given — with the
    ///     funding payments of that time (spec market-overview «График пары»); the open interest of the page comes by
    ///     <c>GetPairOpenInterest</c> (task 19.7).
    /// </summary>
    /// <param name="symbol">The pair.</param>
    /// <param name="timeframe">One of <c>5m</c>, <c>15m</c>, <c>1h</c>, <c>4h</c>, <c>1d</c>.</param>
    /// <param name="before">Milliseconds since 1970: the page ends there.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet("pairs/{symbol}/chart", Name = "GetPairChart")]
    [ProducesResponseType<PairChartResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<PairChartResponse>> Chart(string symbol, [FromQuery] string? timeframe, [FromQuery] long? before, CancellationToken cancellation)
    {
        DateTimeOffset? end = before is { } milliseconds ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) : null;
        return await Read<PairChartResponse>(async () => await sender.Send(new GetPairChartQuery(symbol, timeframe, end), cancellation) is { } chart ? MarketResponses.Of(symbol, chart) : null, symbol);
    }

    /// <summary>
    ///     The open interest of the page of the chart with the same <paramref name="before" /> (task 19.7; spec market-overview
    ///     «OI и фандинг под графиком»): in coins, the last point of each candle of the window. Its own request: the page draws
    ///     the candles and the payments without waiting for it, and its error does not take the chart down.
    /// </summary>
    /// <param name="symbol">The pair.</param>
    /// <param name="timeframe">One of <c>5m</c>, <c>15m</c>, <c>1h</c>, <c>4h</c>, <c>1d</c>.</param>
    /// <param name="before">Milliseconds since 1970: the page ends there.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet("pairs/{symbol}/chart/open-interest", Name = "GetPairOpenInterest")]
    [ProducesResponseType<PairOpenInterestResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<PairOpenInterestResponse>> ChartOpenInterest(string symbol, [FromQuery] string? timeframe, [FromQuery] long? before, CancellationToken cancellation)
    {
        DateTimeOffset? end = before is { } milliseconds ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) : null;
        return await Read<PairOpenInterestResponse>(async () => await sender.Send(new GetPairOpenInterestQuery(symbol, timeframe, end), cancellation) is { } interest ? MarketResponses.Of(symbol, interest) : null, symbol);
    }

    /// <summary>
    ///     The tab «Спот и монета» of the pair (change redesign-pair-page, spec pair-spot «Спот в ответе API»): the basis, the
    ///     turnovers and the net buys of the contract and of its spot pair, the open interest of the coin; counted again at
    ///     least every minute. A pair without a spot pair has the open interest of its coin only.
    /// </summary>
    /// <param name="symbol">The pair.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet("pairs/{symbol}/spot", Name = "GetPairSpot")]
    [ProducesResponseType<PairSpotResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<PairSpotResponse>> Spot(string symbol, CancellationToken cancellation)
    {
        return await Read<PairSpotResponse>(async () => await sender.Send(new GetPairSpotQuery(symbol), cancellation) is { } spot ? MarketResponses.Of(symbol, spot) : null, symbol);
    }

    /// <summary>
    ///     The key levels and «Индикаторы сейчас» of the pair and the place of its open interest in its year (change
    ///     redesign-pair-page, spec pair-summary «Обновление и ответ «Индикаторов сейчас»»): one answer, counted again at
    ///     least every 5 minutes.
    /// </summary>
    /// <param name="symbol">The pair.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet("pairs/{symbol}/indicators", Name = "GetPairIndicators")]
    [ProducesResponseType<PairIndicatorsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<PairIndicatorsResponse>> Indicators(string symbol, CancellationToken cancellation)
    {
        return await Read<PairIndicatorsResponse>(async () => await sender.Send(new GetPairIndicatorsQuery(symbol), cancellation) is { } indicators ? MarketResponses.Of(symbol, indicators) : null, symbol);
    }

    /// <summary>
    ///     The funding of the pair (change redesign-pair-page, spec pair-funding-costs «Фандинг в ответе API»): the rate of the
    ///     next payment, the next payment and the step, the sums of four periods and the rate of a year; for a share nothing.
    /// </summary>
    /// <param name="symbol">The pair.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet("pairs/{symbol}/funding", Name = "GetPairFunding")]
    [ProducesResponseType<PairFundingResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<PairFundingResponse>> Funding(string symbol, CancellationToken cancellation)
    {
        return await Read<PairFundingResponse>(async () => await sender.Send(new GetPairFundingQuery(symbol), cancellation) is { } funding ? MarketResponses.Of(symbol, funding) : null, symbol);
    }

    /// <summary>
    ///     A page of the funding payments of the pair, the newest first, 50 a page (spec pair-funding-costs «Таблица выплат»).
    /// </summary>
    /// <param name="symbol">The pair.</param>
    /// <param name="page">The page, from 1.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet("pairs/{symbol}/funding/payments", Name = "GetPairFundingPayments")]
    [ProducesResponseType<PairFundingPaymentsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<PairFundingPaymentsResponse>> FundingPayments(string symbol, [FromQuery] int? page, CancellationToken cancellation)
    {
        return await Read<PairFundingPaymentsResponse>(async () => await sender.Send(new GetPairFundingPaymentsQuery(symbol, page ?? 1), cancellation) is { } payments ? MarketResponses.Of(symbol, payments) : null, symbol);
    }

    /// <summary>
    ///     The predicted funding rate of the page of the chart with the same <paramref name="before" /> (change
    ///     redesign-pair-page, spec pair-indicators «Прогнозная ставка фандинга»): the last rate of every candle of the page;
    ///     the first page has the current candle too.
    /// </summary>
    /// <param name="symbol">The pair.</param>
    /// <param name="timeframe">One of <c>5m</c>, <c>15m</c>, <c>1h</c>, <c>4h</c>, <c>1d</c>.</param>
    /// <param name="before">Milliseconds since 1970: the page ends there.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet("pairs/{symbol}/chart/funding-rate", Name = "GetPairChartFundingRate")]
    [ProducesResponseType<PairChartFundingRateResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<PairChartFundingRateResponse>> ChartFundingRate(string symbol, [FromQuery] string? timeframe, [FromQuery] long? before, CancellationToken cancellation)
    {
        DateTimeOffset? end = before is { } milliseconds ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) : null;
        return await Read<PairChartFundingRateResponse>(async () => await sender.Send(new GetPairChartFundingRateQuery(symbol, timeframe, end), cancellation) is { } rates ? MarketResponses.Of(symbol, rates) : null, symbol);
    }

    /// <summary>
    ///     The liquidations of the pair (change redesign-pair-page, spec pair-liquidations «Ликвидации в ответе API»): the ten
    ///     windows that end now and the twenty largest minutes of the day; for a share nothing. Its own request: a failure of
    ///     the market-data service is a failure of its blocks.
    /// </summary>
    /// <param name="symbol">The pair.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet("pairs/{symbol}/liquidations", Name = "GetPairLiquidations")]
    [ProducesResponseType<PairLiquidationsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<PairLiquidationsResponse>> Liquidations(string symbol, CancellationToken cancellation)
    {
        return await Read<PairLiquidationsResponse>(async () => await sender.Send(new GetPairLiquidationsQuery(symbol), cancellation) is { } liquidations ? MarketResponses.Of(symbol, liquidations) : null, symbol);
    }

    /// <summary>
    ///     The liquidations of the page of the chart with the same <paramref name="before" /> (change redesign-pair-page, spec
    ///     pair-liquidations «Ликвидации по свечам»): the liquidations of longs and of shorts of every candle of the page; the
    ///     first page has the current candle too.
    /// </summary>
    /// <param name="symbol">The pair.</param>
    /// <param name="timeframe">One of <c>5m</c>, <c>15m</c>, <c>1h</c>, <c>4h</c>, <c>1d</c>.</param>
    /// <param name="before">Milliseconds since 1970: the page ends there.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet("pairs/{symbol}/chart/liquidations", Name = "GetPairChartLiquidations")]
    [ProducesResponseType<PairChartLiquidationsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<PairChartLiquidationsResponse>> ChartLiquidations(string symbol, [FromQuery] string? timeframe, [FromQuery] long? before, CancellationToken cancellation)
    {
        DateTimeOffset? end = before is { } milliseconds ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) : null;
        return await Read<PairChartLiquidationsResponse>(async () => await sender.Send(new GetPairChartLiquidationsQuery(symbol, timeframe, end), cancellation) is { } liquidations ? MarketResponses.Of(symbol, liquidations) : null, symbol);
    }

    /// <summary>
    ///     The order book of the pair for the tab «Стакан» (change add-pair-order-book, spec pair-order-book «Стакан в ответе
    ///     API»): the book now with four bands and the reach of the book, the threshold of a wall and its four steps, the tiles
    ///     and the open walls not smaller than <paramref name="step" />. The book is kept 3 seconds; a share of MOEX and a pair
    ///     outside the set are 404.
    /// </summary>
    /// <param name="symbol">The pair.</param>
    /// <param name="step">The multiplier of the threshold of the smallest wall: 1, 2, 5 or 10; 1 otherwise.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet("pairs/{symbol}/order-book", Name = "GetPairOrderBook")]
    [ProducesResponseType<PairOrderBookResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<PairOrderBookResponse>> OrderBook(string symbol, [FromQuery] int? step, CancellationToken cancellation)
    {
        return await Read<PairOrderBookResponse>(async () => await sender.Send(new GetPairOrderBookQuery(symbol, step), cancellation) is { } book ? MarketResponses.Of(symbol, book) : null, symbol);
    }

    /// <summary>
    ///     A page of the history of walls of the pair (change add-pair-order-book, spec pair-order-book «Таблица «Открытые /
    ///     История»»): the walls of 90 days not smaller than <paramref name="step" />, from the latest start back, 50 a page,
    ///     and how many stood in the last 24 hours. A page goes on from the cursor of the page before (second review,
    ///     finding J). A share of MOEX and a pair outside the set are 404; a cursor that is not one is 422.
    /// </summary>
    /// <param name="symbol">The pair.</param>
    /// <param name="step">The multiplier of the threshold of the smallest wall: 1, 2, 5 or 10; 1 otherwise.</param>
    /// <param name="after">The cursor of the page before, <c>next</c> of its answer; the first page without it.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet("pairs/{symbol}/order-book/walls", Name = "GetPairBookWalls")]
    [ProducesResponseType<PairBookWallsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<PairBookWallsResponse>> BookWalls(string symbol, [FromQuery] int? step, [FromQuery] string? after, CancellationToken cancellation)
    {
        return await Read<PairBookWallsResponse>(async () => await sender.Send(new GetPairBookWallsQuery(symbol, step, after), cancellation) is { } walls ? MarketResponses.Of(symbol, walls) : null, symbol);
    }

    /// <summary>
    ///     The book of the page of the chart with the same <paramref name="before" /> (change add-pair-order-book, spec
    ///     pair-indicators «Панели глубины и перевеса стакана», «Панели спреда и проскальзывания»): the minutes of the book of
    ///     every candle of the page with minutes; the first page has the current candle too. A share has none.
    /// </summary>
    /// <param name="symbol">The pair.</param>
    /// <param name="timeframe">One of <c>5m</c>, <c>15m</c>, <c>1h</c>, <c>4h</c>, <c>1d</c>.</param>
    /// <param name="before">Milliseconds since 1970: the page ends there.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet("pairs/{symbol}/chart/order-book", Name = "GetPairChartOrderBook")]
    [ProducesResponseType<PairChartOrderBookResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<PairChartOrderBookResponse>> ChartOrderBook(string symbol, [FromQuery] string? timeframe, [FromQuery] long? before, CancellationToken cancellation)
    {
        DateTimeOffset? end = before is { } milliseconds ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) : null;
        return await Read<PairChartOrderBookResponse>(async () => await sender.Send(new GetPairChartOrderBookQuery(symbol, timeframe, end), cancellation) is { } book ? MarketResponses.Of(symbol, book) : null, symbol);
    }

    /// <summary>
    ///     The walls of the page of the chart with the same <paramref name="before" /> (change add-pair-order-book, spec
    ///     pair-indicators «Стены стакана на графике»): the open walls not smaller than the threshold of the pair and the
    ///     ended ones that stood half a candle and 5 minutes at least, from the candle of their start to that of their end,
    ///     the 300 largest; the first page has the open walls of the book now too. A share has none.
    /// </summary>
    /// <param name="symbol">The pair.</param>
    /// <param name="timeframe">One of <c>5m</c>, <c>15m</c>, <c>1h</c>, <c>4h</c>, <c>1d</c>.</param>
    /// <param name="before">Milliseconds since 1970: the page ends there.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet("pairs/{symbol}/chart/walls", Name = "GetPairChartWalls")]
    [ProducesResponseType<PairChartWallsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<PairChartWallsResponse>> ChartWalls(string symbol, [FromQuery] string? timeframe, [FromQuery] long? before, CancellationToken cancellation)
    {
        DateTimeOffset? end = before is { } milliseconds ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) : null;
        return await Read<PairChartWallsResponse>(async () => await sender.Send(new GetPairChartWallsQuery(symbol, timeframe, end), cancellation) is { } walls ? MarketResponses.Of(symbol, walls) : null, symbol);
    }

    /// <summary>
    ///     The map of the book of the page of the chart with the same <paramref name="before" /> (change add-pair-order-book,
    ///     spec pair-indicators «Карта стакана на графике»): a column a closed candle, as far back as the service keeps them;
    ///     the answer is compressed. A share has none.
    /// </summary>
    /// <param name="symbol">The pair.</param>
    /// <param name="timeframe">One of <c>5m</c>, <c>15m</c>, <c>1h</c>, <c>4h</c>, <c>1d</c>.</param>
    /// <param name="before">Milliseconds since 1970: the page ends there.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet("pairs/{symbol}/chart/book-map", Name = "GetPairChartBookMap")]
    [ProducesResponseType<PairChartBookMapResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<PairChartBookMapResponse>> ChartBookMap(string symbol, [FromQuery] string? timeframe, [FromQuery] long? before, CancellationToken cancellation)
    {
        DateTimeOffset? end = before is { } milliseconds ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) : null;
        return await Read<PairChartBookMapResponse>(async () => await sender.Send(new GetPairChartBookMapQuery(symbol, timeframe, end), cancellation) is { } map ? MarketResponses.Of(symbol, map) : null, symbol);
    }

    /// <summary>
    ///     The long/short ratio of the pair (change redesign-pair-page, spec pair-long-short «Доля лонгов в ответе API»): its
    ///     last point and its change in the ten windows; for a share nothing. Its own request: the page of the pair is read from
    ///     the base and does not wait for the market-data service, and a failure of the service is a failure of its blocks.
    /// </summary>
    /// <param name="symbol">The pair.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet("pairs/{symbol}/long-short", Name = "GetPairLongShort")]
    [ProducesResponseType<PairLongShortResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<PairLongShortResponse>> LongShort(string symbol, CancellationToken cancellation)
    {
        return await Read<PairLongShortResponse>(async () => await sender.Send(new GetPairLongShortQuery(symbol), cancellation) is { } ratio ? MarketResponses.Of(symbol, ratio) : null, symbol);
    }

    /// <summary>
    ///     The long/short ratio of the page of the chart with the same <paramref name="before" /> (change redesign-pair-page,
    ///     spec pair-long-short «Доля лонгов по свечам»): the share of longs of every candle of the page.
    /// </summary>
    /// <param name="symbol">The pair.</param>
    /// <param name="timeframe">One of <c>5m</c>, <c>15m</c>, <c>1h</c>, <c>4h</c>, <c>1d</c>.</param>
    /// <param name="before">Milliseconds since 1970: the page ends there.</param>
    /// <param name="cancellation">The request was given up.</param>
    [HttpGet("pairs/{symbol}/chart/long-short", Name = "GetPairChartLongShort")]
    [ProducesResponseType<PairChartLongShortResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<PairChartLongShortResponse>> ChartLongShort(string symbol, [FromQuery] string? timeframe, [FromQuery] long? before, CancellationToken cancellation)
    {
        DateTimeOffset? end = before is { } milliseconds ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) : null;
        return await Read<PairChartLongShortResponse>(async () => await sender.Send(new GetPairChartLongShortQuery(symbol, timeframe, end), cancellation) is { } ratio ? MarketResponses.Of(symbol, ratio) : null, symbol);
    }

    /// <summary>
    ///     The live candle of the pair on the timeframe as <c>text/event-stream</c> (spec market-overview «Живая свеча»): an
    ///     event <c>candle</c> with <see cref="LiveCandleResponse" /> no more than once a second and the closed candle at the
    ///     end of its window, until the page goes. A pair outside the set is 404 before the stream; a failure of the feed ends
    ///     the stream with an event <c>error</c>, and the page connects again (task 18.11).
    /// </summary>
    [HttpGet("pairs/{symbol}/live", Name = "StreamLiveCandle")]
    [Produces("text/event-stream")]
    [ProducesResponseType<LiveCandleResponse>(StatusCodes.Status200OK, "text/event-stream")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ErrorResponse>(StatusCodes.Status422UnprocessableEntity)]
    public async Task Live(string symbol, [FromQuery] string? timeframe, CancellationToken cancellation)
    {
        if (!Timeframes.TryParse(timeframe, out TimeSpan length))
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            await Response.WriteAsJsonAsync(new ErrorResponse([new RequestError("InvalidTimeframe", $"таймфрейм — один из {Timeframes.Listed}") { Field = "timeframe" }]), cancellation);
            return;
        }

        Instrument? listed;
        try
        {
            listed = await pairs.Find(symbol, cancellation);
        }
        catch (HistoryUnavailableException exception)
        {
            Write(exception, "live");
            await Results.Problem(ServiceDown, statusCode: StatusCodes.Status502BadGateway).ExecuteAsync(HttpContext);
            return;
        }

        if (listed is null)
        {
            await Results.Problem($"{symbol} нет среди торгуемых бессрочных USDT-пар.", statusCode: StatusCodes.Status404NotFound).ExecuteAsync(HttpContext);
            return;
        }

        Response.Headers.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        await Response.WriteAsync(": live\n\n", cancellation);
        await Response.Body.FlushAsync(cancellation);
        try
        {
            await foreach (LiveCandle candle in live.Listen(symbol, length, cancellation))
            {
                await Response.WriteAsync($"event: candle\ndata: {JsonSerializer.Serialize(MarketResponses.Of(candle), Json)}\n\n", cancellation);
                await Response.Body.FlushAsync(cancellation);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // The page went.
        }
        catch (Exception exception) when (!cancellation.IsCancellationRequested)
        {
            // The feed failed: the page is told, the stream ends, and the page connects again.
            Write(exception, "live");
            await Response.WriteAsync($"event: error\ndata: {JsonSerializer.Serialize(new { message = ServiceDown }, Json)}\n\n", cancellation);
            await Response.Body.FlushAsync(cancellation);
        }
    }

    private ObjectResult NotFound(string symbol)
    {
        return Problem($"{symbol} нет среди торгуемых бессрочных USDT-пар.", statusCode: StatusCodes.Status404NotFound);
    }

    /// <summary>
    ///     How long a request of the page of a pair waits for its answer, of real time (spec pair-page-layout «Общий срок
    ///     запроса страницы пары»): each read has a limit of 10 seconds, but the reads of one request go one after another —
    ///     the list of pairs, the catalog of coins, the candles —, and a service that answers each just inside the limit added
    ///     them up to minutes on the stand (review of group 11). The read goes on, and its answer is kept for the next request.
    /// </summary>
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(14);

    /// <summary>
    ///     The answer of a request that reads the market-data service, within <see cref="Deadline" /> of real time: null is a
    ///     pair outside the set (404). Past the deadline the request answers 502 «Сервис данных не отвечает», and the read goes
    ///     on without the request — it builds its answer without the controller, and its failure is written to the journal by
    ///     the rule of a failed read (closing review of group 11).
    /// </summary>
    private async Task<ActionResult<T>> Read<T>(Func<Task<T?>> read, string symbol)
        where T : class
    {
        string route = Route();
        long started = TimeProvider.System.GetTimestamp();
        Task<T?> reading = read();
        try
        {
            return await reading.WaitAsync(Deadline, TimeProvider.System) is { } found ? found : NotFound(symbol);
        }
        catch (TimeoutException)
        {
            _ = reading.ContinueWith(
                task => Write(task.Exception!.GetBaseException(), route),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            Late(route, TimeProvider.System.GetElapsedTime(started));
            return Problem(ServiceDown, statusCode: StatusCodes.Status502BadGateway);
        }
        catch (IdeasRequestException exception)
        {
            return UnprocessableEntity(new ErrorResponse([.. exception.Errors.Select(RequestErrors.Of)]));
        }
        catch (HistoryUnavailableException exception)
        {
            Write(exception, route);
            return Problem(ServiceDown, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    // A request past its deadline goes to the journal once a minute for each route (closing review of group 11): how long it
    // waited, the state of the thread pool and the oldest read under way — what tells a request that waits for something
    // outside the limits of its reads.
    private void Late(string route, TimeSpan took)
    {
        if (!journal.Due($"deadline:{route}"))
        {
            return;
        }

        (string Key, TimeSpan Age)? oldest = memory.Oldest();
        logger.LogWarning(
            "A request of {Route} did not end in {Deadline} s ({Took} ms) and was answered 502; the thread pool has {Pending} items waiting and {Threads} threads; the oldest read under way is {Read} for {Age} ms. Not written again for this route for a minute.",
            route,
            (long)Deadline.TotalSeconds,
            (long)took.TotalMilliseconds,
            ThreadPool.PendingWorkItemCount,
            ThreadPool.ThreadCount,
            oldest?.Key ?? "none",
            (long)(oldest?.Age.TotalMilliseconds ?? 0));
    }

    private string Route()
    {
        return (HttpContext.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? Request.Path.Value ?? "";
    }

    // The answer of a request that reads only the base: no deadline, no word of the market-data service.
    private async Task<ActionResult<T>> Answer<T>(Func<Task<ActionResult<T>>> act)
    {
        try
        {
            return await act();
        }
        catch (IdeasRequestException exception)
        {
            return UnprocessableEntity(new ErrorResponse([.. exception.Errors.Select(RequestErrors.Of)]));
        }
        catch (HistoryUnavailableException exception)
        {
            Write(exception, (HttpContext.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? Request.Path.Value ?? "");
            return Problem(ServiceDown, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    // A failed read goes to the journal once a minute for each route, with its stack (review of the stand).
    private void Write(Exception exception, string route)
    {
        if (journal.Due(route))
        {
            logger.LogWarning(exception, "A read of the market-data service failed on {Route}; not written again for this route for a minute.", route);
        }
    }
}
