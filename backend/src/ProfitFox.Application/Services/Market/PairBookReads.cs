using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Services.Market;

/// <summary>
///     The reads of the order book of the page of a pair (change add-pair-order-book, design.md, decision 4): the book now,
///     kept 3 seconds, and the walls of a window of its history, kept 15 seconds, each under the limit of the page and shared
///     by all who ask while it goes. A read out of the time of the page is a failure of the service.
/// </summary>
public sealed class PairBookReads(IPairOrderBook book, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
{
    /// <summary>
    ///     How long the book now of a pair is kept (spec pair-order-book «Источник книги»).
    /// </summary>
    public static readonly TimeSpan NowKeep = TimeSpan.FromSeconds(3);

    /// <summary>
    ///     How long a read of the history of walls is kept (design.md, decision 4).
    /// </summary>
    public static readonly TimeSpan WallsKeep = TimeSpan.FromSeconds(15);

    /// <summary>
    ///     The end of a window of the history read at <paramref name="moment" /> (second review, finding D): the moment rounded
    ///     up to a step of <see cref="WallsKeep" />, so that the reads of a step have one key and one answer is kept for them.
    /// </summary>
    public static DateTimeOffset WindowEnd(DateTimeOffset moment)
    {
        return new DateTimeOffset(moment.UtcTicks - (moment.UtcTicks % WallsKeep.Ticks), TimeSpan.Zero) + WallsKeep;
    }

    /// <summary>
    ///     The book of the instrument now.
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public Task<OrderBookNow> Now(string instrumentId, string symbol, CancellationToken cancellation)
    {
        return memory.Get($"order-book:{instrumentId}", NowKeep, () => Run(symbol, steps => book.Now(instrumentId, CancellationToken.None, steps)), brief: null, cancellation);
    }

    /// <summary>
    ///     All the walls of the instrument that stood in [<paramref name="from" />, <paramref name="to" />), placed at least for
    ///     <paramref name="minTurnover" />, the latest start first, read on from the cursor of each answer of the service until
    ///     <paramref name="most" /> are held or none is left; and whether more are left.
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public Task<(IReadOnlyList<BookWall> Walls, bool More)> Walls(string instrumentId, string symbol, DateTimeOffset from, DateTimeOffset to, decimal? minTurnover, int most, CancellationToken cancellation)
    {
        return Walls(instrumentId, symbol, from, to, minTurnover, null, most, cancellation);
    }

    /// <summary>
    ///     As the other, the walls standing shorter than <paramref name="minSeconds" /> left out by the service.
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public Task<(IReadOnlyList<BookWall> Walls, bool More)> Walls(string instrumentId, string symbol, DateTimeOffset from, DateTimeOffset to, decimal? minTurnover, int? minSeconds, int most, CancellationToken cancellation)
    {
        return memory.Get(
            $"order-book-walls:{instrumentId}:{from.ToUnixTimeSeconds()}:{to.ToUnixTimeSeconds()}:{minTurnover}:{minSeconds}:{most}",
            WallsKeep,
            () => Run(symbol, async steps =>
            {
                List<BookWall> walls = [];
                string? cursor = null;
                do
                {
                    BookWallPage page = await book.Walls(instrumentId, from, to, minTurnover, minSeconds, cursor, CancellationToken.None, steps);
                    walls.AddRange(page.Walls);
                    cursor = page.Next;
                }
                while (cursor is not null && walls.Count < most);

                return ((IReadOnlyList<BookWall>)[.. walls.Take(most)], cursor is not null || walls.Count > most);
            }),
            brief: null,
            cancellation);
    }

    private async Task<T> Run<T>(string symbol, Func<IReadSteps, Task<T>> read)
    {
        try
        {
            return await read((reads ?? new PageReads(time)).Of(symbol));
        }
        catch (ReadTimedOutException exception)
        {
            throw new HistoryUnavailableException("The order book of the market-data service did not come within the limit of the page.", exception);
        }
    }
}
