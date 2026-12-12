using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Domain.Services.MarketData;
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

    /// <summary>
    ///     One answer of the history of walls of the window after <paramref name="cursor" />, in the order of the service, kept
    ///     15 seconds (third review, finding L).
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public Task<BookWallPage> WallsAfter(string instrumentId, string symbol, DateTimeOffset from, DateTimeOffset to, decimal? minTurnover, string? cursor, CancellationToken cancellation)
    {
        return memory.Get(
            $"order-book-walls-after:{instrumentId}:{from.ToUnixTimeSeconds()}:{to.ToUnixTimeSeconds()}:{minTurnover}:{cursor}",
            WallsKeep,
            () => Run(symbol, steps => book.Walls(instrumentId, from, to, minTurnover, null, cursor, CancellationToken.None, steps)),
            brief: null,
            cancellation);
    }

    /// <summary>
    ///     The cursor of the history after <paramref name="wall" />, as the service reads it.
    /// </summary>
    public string CursorAfter(BookWall wall)
    {
        return book.CursorAfter(wall);
    }

    /// <summary>
    ///     Whether <paramref name="text" /> is a cursor of the history the service reads.
    /// </summary>
    public bool IsCursor(string text)
    {
        return book.IsCursor(text);
    }

    /// <summary>
    ///     The <paramref name="count" /> largest of the walls of the instrument that stood in [<paramref name="from" />,
    ///     <paramref name="to" />) at least <paramref name="minSeconds" />, of those <paramref name="eligible" /> takes, by
    ///     <see cref="OrderBookTabs.Size" /> (second review, finding C). The service answers the latest start first, 1000 at a
    ///     time; once <paramref name="count" /> walls are held, the older part is asked again with the least turnover of the
    ///     smallest of the largest held: a wall placed for less is smaller and cannot be one of them, and an open one is never
    ///     larger than what was placed. So the answer is exact and the reads are few; past <see cref="MostReads" /> reads the
    ///     largest of what was read are given.
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public Task<IReadOnlyList<BookWall>> LargestWalls(string instrumentId, string symbol, DateTimeOffset from, DateTimeOffset to, int minSeconds, int count, Func<BookWall, bool> eligible)
    {
        return Run(symbol, async steps =>
        {
            Dictionary<(Domain.ValueObjects.MarketData.Enums.BookSide, decimal, DateTimeOffset), BookWall> held = [];
            decimal? least = null;
            DateTimeOffset end = to;
            string? cursor = null;
            for (int read = 0; read < MostReads; read++)
            {
                BookWallPage page = await book.Walls(instrumentId, from, end, least, minSeconds, cursor, CancellationToken.None, steps);
                foreach (BookWall wall in page.Walls)
                {
                    held[(wall.Side, wall.Price, wall.StartedAt)] = wall;
                }

                if (page.Next is null || page.Walls.Count == 0)
                {
                    break;
                }

                decimal[] sizes = [.. held.Values.Where(eligible).Select(OrderBookTabs.Size).OrderByDescending(size => size).Take(count)];
                if (sizes.Length == count && (least is null || sizes[^1] > least))
                {
                    // The floor rose: the older part from the oldest start read, asked anew with it.
                    least = sizes[^1];
                    end = page.Walls.Min(wall => wall.StartedAt) + TimeSpan.FromSeconds(1);
                    cursor = null;
                }
                else
                {
                    cursor = page.Next;
                }
            }

            return (IReadOnlyList<BookWall>)[.. held.Values.Where(eligible).OrderByDescending(OrderBookTabs.Size).Take(count)];
        });
    }

    /// <summary>
    ///     The most reads of the service one count of the largest walls makes: 20 000 walls at most.
    /// </summary>
    public const int MostReads = 20;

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
