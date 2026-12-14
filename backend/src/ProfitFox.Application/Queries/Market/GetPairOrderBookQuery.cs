using MediatR;

using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The order book of a pair for the tab «Стакан» (change add-pair-order-book, spec pair-order-book «Стакан в ответе API»):
///     the book now and the tab counted for the step of <see cref="Step" />, the first one when it is not one of the four.
/// </summary>
public sealed record GetPairOrderBookQuery(string Symbol, int? Step) : IRequest<PairOrderBookInternal?>;

/// <summary>
///     The book of a pair now and its tab. Null for a pair outside the set and for a share of MOEX.
/// </summary>
public sealed record PairOrderBookInternal(OrderBookNow Book, OrderBookTab Tab);
