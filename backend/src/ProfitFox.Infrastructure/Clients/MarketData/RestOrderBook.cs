using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Infrastructure.Clients.MarketData;

/// <summary>
///     The order book of a pair over the REST of the market-data service (change add-pair-order-book, design.md, decision 2).
/// </summary>
public sealed class RestOrderBook(HttpClient http) : IPairOrderBook
{
    /// <inheritdoc />
    public Task<OrderBookNow> Now(string instrumentId, CancellationToken cancellation, IReadSteps? steps = null)
    {
        throw new NotImplementedException();
    }

    /// <inheritdoc />
    public Task<BookWallPage> Walls(string instrumentId, DateTimeOffset from, DateTimeOffset to, decimal? minTurnover, int? minSeconds, string? cursor, CancellationToken cancellation, IReadSteps? steps = null)
    {
        throw new NotImplementedException();
    }
}
