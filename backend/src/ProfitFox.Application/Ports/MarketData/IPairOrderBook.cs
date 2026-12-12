using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Ports.MarketData;

/// <summary>
///     The order book of a pair from the market-data service (change add-pair-order-book, design.md, decision 2): the book now
///     with its open walls, and the history of walls. The stand neither asks the exchange for it nor keeps it.
/// </summary>
public interface IPairOrderBook
{
    /// <summary>
    ///     The book of the instrument now; <see cref="OrderBookNow.None" /> for one that is not collected. With
    ///     <paramref name="steps" />, the read runs under the limit of the page.
    /// </summary>
    /// <exception cref="Exceptions.HistoryUnavailableException">The service did not answer or refused.</exception>
    /// <exception cref="Exceptions.ReadTimedOutException">The read did not end within the limit of <paramref name="steps" />.</exception>
    Task<OrderBookNow> Now(string instrumentId, CancellationToken cancellation, IReadSteps? steps = null);

    /// <summary>
    ///     A page of the walls of the instrument that stood in [<paramref name="from" />, <paramref name="to" />), the latest
    ///     start first, at most 1000: those placed at least for <paramref name="minTurnover" /> USDT and standing at least
    ///     <paramref name="minSeconds" />, from <paramref name="cursor" /> — the <see cref="BookWallPage.Next" /> of the page
    ///     before. With <paramref name="steps" />, the read runs under the limit of the page.
    /// </summary>
    /// <exception cref="Exceptions.HistoryUnavailableException">The service did not answer or refused.</exception>
    /// <exception cref="Exceptions.ReadTimedOutException">The read did not end within the limit of <paramref name="steps" />.</exception>
    Task<BookWallPage> Walls(string instrumentId, DateTimeOffset from, DateTimeOffset to, decimal? minTurnover, int? minSeconds, string? cursor, CancellationToken cancellation, IReadSteps? steps = null);
}
