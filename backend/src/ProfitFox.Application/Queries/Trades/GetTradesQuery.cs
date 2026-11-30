using MediatR;

using ProfitFox.Application.Contracts.Trades;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Queries.Filters;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Lists;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Lists;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Queries.Trades;

/// <summary>
///     A page of the open trades — every state that holds its pair — or of the closed and cancelled ones (change
///     take-idea-trades, design.md, decision 13; spec idea-trades «Раздел „Сделки“»), sorted by a column of
///     <see cref="ListFields.Trades" />: the open by the click from the newest by default, the closed by the exit. With the
///     numbers of both tabs, the sums of the outcomes and of the fees of the closed trades and the sum of the results now of
///     the open ones.
/// </summary>
public sealed record GetTradesQuery(bool Open, ListRequest List) : IRequest<TradeListResult>;

/// <summary>
///     A page of trades, the numbers of the open and of the closed, and over the closed the sum of the outcomes — net of
///     fees — and of the fees, and over the open the sum of their results now.
/// </summary>
public sealed record TradeListResult(ListPage<TradeListItem> Page, int Open, int Closed, decimal ClosedResult, decimal ClosedFees, decimal OpenUnrealised);

/// <summary>
///     One trade by its id as its row of the list: with the outcome of its idea and the orders of its levels (change
///     add-trade-window, design.md, decision 5), and the price of the limit of the loss of the settings now (change
///     edit-trade-stop-and-plan, design.md, decision 9).
/// </summary>
public sealed record GetTradeQuery(Guid Id) : IRequest<TradeWindowInternal>;

internal sealed class GetTradesQueryHandler(ITradeRepository trades, ITradeSettingsRepository settings, IExchangeMarket market)
    : IRequestHandler<GetTradesQuery, TradeListResult>, IRequestHandler<GetTradeQuery, TradeWindowInternal>
{
    /// <exception cref="IdeasRequestException">The field of sorting or the page is refused.</exception>
    public async Task<TradeListResult> Handle(GetTradesQuery request, CancellationToken cancellationToken)
    {
        ListOrder order = FilterResolver.Order(ListFields.Trades, request.Open ? "created" : "exitTime", request.List);
        ListPage<TradeListItem> page = await trades.ListAsync(new TradeListQuery(request.Open, order), cancellationToken);
        (int open, int closed, decimal result, decimal fees, decimal unrealised) = await trades.CountsAsync(cancellationToken);
        return new TradeListResult(page, open, closed, result, fees, unrealised);
    }

    /// <exception cref="KeyNotFoundException">There is no trade of the id.</exception>
    public async Task<TradeWindowInternal> Handle(GetTradeQuery request, CancellationToken cancellationToken)
    {
        TradeListItem item = await trades.ItemAsync(request.Id, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {request.Id}.");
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

        decimal? limit = (await settings.GetAsync(cancellationToken)).MaxLossPercent is { } percent ? trade.LimitStop(percent, rules?.TickSize ?? 0m) : null;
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
