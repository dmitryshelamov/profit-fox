using Bybit.Net.Clients;
using Bybit.Net.Enums;
using Bybit.Net.Objects.Models.V5;

using Microsoft.Extensions.Logging;

using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.ValueObjects.Candidates;

namespace ProfitFox.Infrastructure.Clients.Bybit;

/// <summary>
///     The public book of Bybit v5 for the pilot of candidates (change add-idea-candidate-shadow, design.md, decision 3):
///     <c>GET /v5/market/orderbook</c> in the category <c>linear</c> with the asked depth, no key. The snapshot carries the time
///     of the exchange (<c>ts</c>), when the request began and when its answer came by the clock of the process.
/// </summary>
internal sealed class BybitOrderBookClient(HttpClient http, BybitSettings settings, TimeProvider time, ILogger<BybitOrderBookClient>? logger = null) : IOrderBookSource
{
    private readonly BybitCalls _calls = new BybitCalls(http, settings, logger);

    public async Task<OrderBookSnapshot?> OrderBookAsync(string symbol, int depth, CancellationToken cancellationToken)
    {
        using BybitRestClient client = _calls.Client(null);
        DateTimeOffset requested = time.GetUtcNow();
        BybitOrderbook book = _calls.Read("orderbook", await client.V5Api.ExchangeData.GetOrderbookAsync(Category.Linear, symbol, depth, cancellationToken));
        DateTimeOffset received = time.GetUtcNow();
        if (!string.Equals(book.Symbol, symbol, StringComparison.Ordinal))
        {
            return null;
        }

        return new OrderBookSnapshot(
            symbol,
            [.. book.Bids.Select(level => new BookLevel(level.Price, level.Quantity))],
            [.. book.Asks.Select(level => new BookLevel(level.Price, level.Quantity))],
            new DateTimeOffset(DateTime.SpecifyKind(book.Timestamp, DateTimeKind.Utc)),
            requested,
            received);
    }
}
