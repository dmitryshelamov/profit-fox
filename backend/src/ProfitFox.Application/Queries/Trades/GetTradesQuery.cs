using MediatR;

using ProfitFox.Application.Contracts.Trades;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Application.Queries.Filters;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Lists;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Lists;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Queries.Trades;

/// <summary>
///     A page of the open trades — every state that holds its pair — or of the closed and cancelled ones (change
///     take-idea-trades, design.md, decision 13; spec idea-trades «Раздел „Сделки“»), sorted by a column of
///     <see cref="ListFields.Trades" />: the open by the click from the newest by default, the closed by the exit. With the
///     numbers of both tabs, the sums of the outcomes and of the fees of the closed trades and the sum of the results now of
///     the open ones. With <paramref name="Symbol" />, only the trades of that pair (change add-manual-trades, design.md, decision
///     5); the numbers stay those of all trades.
/// </summary>
public sealed record GetTradesQuery(bool Open, ListRequest List, string? Symbol = null) : IRequest<TradeListResult>;

/// <summary>
///     A page of trades, the numbers of the open and of the closed, and over the closed the sum of the outcomes — net of
///     fees — and of the fees, and over the open the sum of their results now.
/// </summary>
public sealed record TradeListResult(ListPage<TradeListItem> Page, int Open, int Closed, decimal ClosedResult, decimal ClosedFees, decimal OpenUnrealised)
{
    /// <summary>
    ///     The sums of the trades on the shares in roubles (change take-moex-idea-trades): roubles and USDT are never added.
    /// </summary>
    public (decimal ClosedResult, decimal ClosedFees, decimal OpenUnrealised) Shares { get; init; }

    /// <summary>
    ///     Whether the main session goes now and when it opens next, when the page holds a trade on a share.
    /// </summary>
    public bool? SessionOpen { get; init; }

    public DateTimeOffset? Opens { get; init; }
}

/// <summary>
///     One trade by its id as its row of the list: with the outcome of its idea and the orders of its levels (change
///     add-trade-window, design.md, decision 5), and the price of the limit of the loss of the settings now (change
///     edit-trade-stop-and-plan, design.md, decision 9).
/// </summary>
public sealed record GetTradeQuery(Guid Id) : IRequest<TradeWindowInternal>;

internal sealed class GetTradesQueryHandler(ITradeRepository trades, ITradeSettingsRepository settings, IExchangeMarket market, ITradingCalendarProvider calendars, TimeProvider time)
    : IRequestHandler<GetTradesQuery, TradeListResult>, IRequestHandler<GetTradeQuery, TradeWindowInternal>
{
    /// <exception cref="IdeasRequestException">The field of sorting or the page is refused.</exception>
    public async Task<TradeListResult> Handle(GetTradesQuery request, CancellationToken cancellationToken)
    {
        ListOrder order = FilterResolver.Order(ListFields.Trades, request.Open ? "created" : "exitTime", request.List);
        ListPage<TradeListItem> page = await trades.ListAsync(new TradeListQuery(request.Open, order, request.Symbol), cancellationToken);
        (int open, int closed, decimal result, decimal fees, decimal unrealised) = await trades.CountsAsync(Exchange.Bybit, cancellationToken);
        (int shareOpen, int shareClosed, decimal shareResult, decimal shareFees, decimal shareUnrealised) = await trades.CountsAsync(Exchange.TInvest, cancellationToken);
        (page, bool? session, DateTimeOffset? opens) = await TradingLeftAsync(page, cancellationToken);
        return new TradeListResult(page, open + shareOpen, closed + shareClosed, result, fees, unrealised)
        {
            Shares = (shareResult, shareFees, shareUnrealised),
            SessionOpen = session,
            Opens = opens
        };
    }

    // The trading time left of the trades on the shares of the page (change take-moex-idea-trades, design.md, decision 3);
    // the calendar is read only when the page holds one.
    private async Task<(ListPage<TradeListItem>, bool?, DateTimeOffset?)> TradingLeftAsync(ListPage<TradeListItem> page, CancellationToken cancellationToken)
    {
        if (!page.Items.Any(item => item.Trade.OnShare))
        {
            return (page, null, null);
        }

        TradingCalendar calendar;
        try
        {
            calendar = await calendars.Get(Exchange.TInvest, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return (page, null, null);
        }

        DateTimeOffset now = time.GetUtcNow();
        (bool open, DateTimeOffset? next) = ShareTrader.Session(calendar, now);
        TimeSpan? session = ShareTrader.SessionLength(calendar, now);
        // The duration of the trade — its own once the owner moved its end (change edit-share-trade-stop-and-end, design.md,
        // decision 4).
        TradeListItem[] items = [.. page.Items.Select(item => item.Trade is { OnShare: true, TradingDuration: { } after } trade
            ? item with { TradingLeft = after - calendar.Elapsed(trade.IdeaMoment!.Value, now) is var left && left > TimeSpan.Zero ? left : TimeSpan.Zero, Session = session }
            : item)];
        return (page with { Items = items }, open, next);
    }

    /// <exception cref="KeyNotFoundException">There is no trade of the id.</exception>
    public async Task<TradeWindowInternal> Handle(GetTradeQuery request, CancellationToken cancellationToken)
    {
        TradeListItem item = await trades.ItemAsync(request.Id, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {request.Id}.");
        if (item.Trade.OnShare)
        {
            // A trade on a share has no rules of Bybit, no limit to count anew and no plan (design.md, decision 20).
            ListPage<TradeListItem> one = (await TradingLeftAsync(new ListPage<TradeListItem>([item], 1, 1, 1), cancellationToken)).Item1;
            return new TradeWindowInternal(one.Items[0], null);
        }

        Trade trade = item.Trade;
        PairRules? rules;
        try
        {
            rules = await market.RulesAsync(trade.Symbol, cancellationToken);
        }
        catch (ExchangeUnavailableException)
        {
            rules = null;
        }

        decimal? limit = (await settings.GetAsync(trade.Exchange, cancellationToken)).MaxLossPercent is { } percent ? trade.LimitStop(percent, rules?.TickSize ?? 0m) : null;
        decimal? breakeven = trade.BreakevenStop;
        if (breakeven is null && trade.Plan.BreakevenTrigger is not null && trade.Numbers.EntryPrice is { } entry && rules is not null)
        {
            // As the trading Worker counts it: from the mean price of the entry and the fee its fills paid.
            TradeFill[] entries = [.. (await trades.FillsAsync(trade.Id, cancellationToken)).Where(fill => fill.Kind == FillKind.Entry)];
            decimal fee = ProfitPlanPrices.EntryFee(entries.Sum(fill => fill.Fee), entries.Sum(fill => fill.Quantity * fill.Price));
            breakeven = ProfitPlanPrices.Of(trade.Plan, trade.Side, entry, fee, trade.Target, trade.Numbers.Entered, rules).Breakeven;
        }

        return new TradeWindowInternal(item, limit, breakeven);
    }
}
