using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.ValueObjects.Candidates;

namespace ProfitFox.Application.Ports.Exchange;

/// <summary>
///     The public book of the USDT perpetuals of the exchange (change add-idea-candidate-shadow, design.md, decision 3): Bybit
///     V5 <c>GET /v5/market/orderbook</c> of the category <c>linear</c> with a limited depth, no key. A snapshot carries the
///     time of the exchange, when the request began and when its answer came.
/// </summary>
public interface IOrderBookSource
{
    /// <summary>
    ///     The book of the pair with at most <paramref name="depth" /> levels a side; null when the exchange does not know the
    ///     pair.
    /// </summary>
    /// <exception cref="ExchangeUnavailableException">The exchange did not answer, or refused for the limit of requests.</exception>
    Task<OrderBookSnapshot?> OrderBookAsync(string symbol, int depth, CancellationToken cancellationToken);
}
