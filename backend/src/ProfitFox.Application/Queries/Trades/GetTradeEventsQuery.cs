using MediatR;

using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Queries.Trades;

/// <summary>
///     The feed of events of one trade for its window (change add-trade-events, design.md, decision 3; spec idea-trades «Лента
///     событий сделки»): its click, orders, fills, payments of funding and close, oldest first, with the fees and the funding
///     over it.
/// </summary>
public sealed record GetTradeEventsQuery(Guid Id) : IRequest<TradeEventFeed>;

internal sealed class GetTradeEventsQueryHandler(ITradeRepository trades) : IRequestHandler<GetTradeEventsQuery, TradeEventFeed>
{
    /// <exception cref="KeyNotFoundException">There is no trade of the id.</exception>
    public async Task<TradeEventFeed> Handle(GetTradeEventsQuery request, CancellationToken cancellationToken)
    {
        TradeBook book = await trades.BookAsync(request.Id, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {request.Id}.");
        return TradeEvents.Of(book);
    }
}
