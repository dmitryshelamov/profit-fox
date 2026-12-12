using System.Globalization;

using MediatR;

using ProfitFox.Application.Contracts.Preview;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.Services.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     A page of the history of walls of a pair (change add-pair-order-book, design.md, decision 4; spec pair-order-book
///     «Таблица «Открытые / История»»): the walls that stood in the last 90 days, placed at least for the step asked — the
///     step goes to the service as its least turnover —, from the latest start back, 50 a page. A page goes on from the
///     cursor of the last wall of the page before (second review, finding J): its start, side and price; the service is
///     asked for the walls that started up to that start, and those up to the wall of the cursor in the order of the pages
///     are left out, so walls that enter the history meanwhile do not move the pages. Each wall is told as the tab shows it,
///     its distance from the mid of the book now. How many walls stood in the last 24 hours is the size of the first answer
///     of the service for them, at most 1000; a second answer is not read for the number. A share of MOEX has no history.
/// </summary>
internal sealed class GetPairBookWallsQueryHandler(ChartPairs pairs, PairBookReads reads, TimeProvider time)
    : IRequestHandler<GetPairBookWallsQuery, PairBookWallsInternal?>
{
    // How far back the history goes: what the service keeps.
    private static readonly TimeSpan Kept = TimeSpan.FromDays(90);

    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    // The walls of 24 hours one answer of the service gives at most.
    private const int DayMost = 1000;

    /// <exception cref="IdeasRequestException">The cursor is not one a page gave.</exception>
    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public async Task<PairBookWallsInternal?> Handle(GetPairBookWallsQuery request, CancellationToken cancellationToken)
    {
        WallCursor? after = null;
        if (request.After is { } text && (after = WallCursor.Parse(text)) is null)
        {
            throw new IdeasRequestException([new PreviewErrorInternal("InvalidCursor", "курсор — тот, что дала страница истории") { Field = "after" }]);
        }

        if (await pairs.Find(request.Symbol, cancellationToken) is not { } pair || pair.Exchange == Exchange.TInvest)
        {
            return null;
        }

        const int Size = GetPairBookWallsQuery.PageSize;
        OrderBookNow now = await reads.Now(pair.Id, request.Symbol, cancellationToken);
        decimal? minSize = OrderBookTabs.MinSize(now.WallThreshold, request.Step);
        DateTimeOffset clock = time.GetUtcNow();
        var second = new DateTimeOffset(clock.UtcTicks - (clock.UtcTicks % TimeSpan.TicksPerSecond), TimeSpan.Zero);
        // One window for the 15 seconds its read is kept (second review, finding D).
        DateTimeOffset end = PairBookReads.WindowEnd(clock);
        DateTimeOffset to = after is { } cursor ? cursor.StartedAt + TimeSpan.FromSeconds(1) : end;
        // A page and the next wall, and room for the walls of the start of the cursor that the page leaves out.
        (IReadOnlyList<BookWall> read, bool more) = await reads.Walls(pair.Id, request.Symbol, end - Kept, to, minSize, (2 * Size) + 1, cancellationToken);
        List<BookWall> walls = [.. read.OrderBy(wall => wall, WallCursor.Order).Where(wall => after is null || WallCursor.Order.Compare(wall, after.Wall) > 0)];
        (IReadOnlyList<BookWall> day, bool dayMore) = await reads.Walls(pair.Id, request.Symbol, end - Day, end, minSize, DayMost, cancellationToken);
        List<BookWall> page = [.. walls.Take(Size)];
        string? next = page.Count == Size && (walls.Count > Size || more) ? WallCursor.Of(page[^1]) : null;
        return new PairBookWallsInternal([.. page.Select(wall => OrderBookTabs.Row(wall, now.Mid, second))], next, day.Count, dayMore);
    }
}

/// <summary>
///     The cursor of a page of the history (second review, finding J): the start in milliseconds, the side and the price of
///     its last wall, in the order of the pages — the latest start first, then the side and the price.
/// </summary>
internal sealed record WallCursor(DateTimeOffset StartedAt, BookSide Side, decimal Price)
{
    /// <summary>
    ///     The order of the walls of the pages.
    /// </summary>
    public static readonly IComparer<BookWall> Order = Comparer<BookWall>.Create((left, right) =>
    {
        int start = right.StartedAt.CompareTo(left.StartedAt);
        int side = start != 0 ? start : left.Side.CompareTo(right.Side);
        return side != 0 ? side : left.Price.CompareTo(right.Price);
    });

    /// <summary>
    ///     A wall that stands where the cursor does in the order of the pages.
    /// </summary>
    public BookWall Wall => new BookWall(Side, Price, StartedAt, null, null, 0m, 0m, 0m, 0m, 0);

    /// <summary>
    ///     The cursor of a wall.
    /// </summary>
    public static string Of(BookWall wall)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{wall.StartedAt.ToUnixTimeMilliseconds()}|{(wall.Side == BookSide.Bid ? "bid" : "ask")}|{wall.Price}");
    }

    /// <summary>
    ///     The cursor of a text, null for a text that is not one.
    /// </summary>
    public static WallCursor? Parse(string text)
    {
        string[] parts = text.Split('|');
        return parts.Length == 3
               && long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long milliseconds)
               && parts[1] is "bid" or "ask"
               && decimal.TryParse(parts[2], NumberStyles.Number, CultureInfo.InvariantCulture, out decimal price)
            ? new WallCursor(DateTimeOffset.FromUnixTimeMilliseconds(milliseconds), parts[1] == "bid" ? BookSide.Bid : BookSide.Ask, price)
            : null;
    }
}
