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

    /// <summary>
    ///     The minutes of the book of the instrument at times in [<paramref name="from" />, <paramref name="to" />), oldest
    ///     first, or with <paramref name="interval" /> (<c>5m</c> to <c>1d</c>, the bounds on its starts in UTC) one row an
    ///     interval, its values the means of its minutes weighted by their samples; an interval without minutes has none, the
    ///     interval that goes on has what is stored of it. Read on from each answer until the window is read. With
    ///     <paramref name="steps" />, the read runs under the limit of the page.
    /// </summary>
    /// <exception cref="Exceptions.HistoryUnavailableException">The service did not answer or refused.</exception>
    /// <exception cref="Exceptions.ReadTimedOutException">The read did not end within the limit of <paramref name="steps" />.</exception>
    Task<IReadOnlyList<BookMinute>> Minutes(string instrumentId, TimeSpan? interval, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null);

    /// <summary>
    ///     The columns of the map of the book of the instrument of <paramref name="interval" /> in [<paramref name="from" />,
    ///     <paramref name="to" />), the bounds on its starts in UTC, oldest first; read on from each answer (at most 200
    ///     columns) until the window is read. The column of a period that goes on is not given. With
    ///     <paramref name="steps" />, the read runs under the limit of the page.
    /// </summary>
    /// <exception cref="Exceptions.HistoryUnavailableException">The service did not answer or refused.</exception>
    /// <exception cref="Exceptions.ReadTimedOutException">The read did not end within the limit of <paramref name="steps" />.</exception>
    Task<BookMap> Map(string instrumentId, TimeSpan interval, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null);

    /// <summary>
    ///     The cursor of the history of walls after <paramref name="wall" />, in the order of the answers of the service — the
    ///     latest start first, then the side and the price from the highest (third review, finding L).
    /// </summary>
    string CursorAfter(BookWall wall);

    /// <summary>
    ///     Whether <paramref name="text" /> is a cursor of the history of walls the service reads.
    /// </summary>
    bool IsCursor(string text);
}
