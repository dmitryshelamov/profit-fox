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
///     step goes to the service as its least turnover —, 50 a page in the order of the service: the latest start first,
///     then the bids before the asks, each from the highest price. A page goes on after the cursor of the service built of
///     the last wall of the page before (reviews 2 and 3, findings J and L): one answer of the service after it holds the
///     page and the wall after it, so walls of one second across pages are each shown once, none is skipped, walls entering
///     the history meanwhile do not move the pages, and a page is short only at the end. Each wall is told as the tab shows
///     it, its distance from the mid of the book now. How many walls stood in the last 24 hours is the size of the first
///     answer of the service for them, at most 1000; a second answer is not read for the number. A share of MOEX has no
///     history.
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
        if (request.After is { } text && !reads.IsCursor(text))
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
        BookWallPage read = await reads.WallsAfter(pair.Id, request.Symbol, end - Kept, end, minSize, request.After, cancellationToken);
        List<BookWall> page = [.. read.Walls.Take(Size)];
        string? next = page.Count == Size && (read.Walls.Count > Size || read.Next is not null) ? reads.CursorAfter(page[^1]) : null;
        (IReadOnlyList<BookWall> day, bool dayMore) = await reads.Walls(pair.Id, request.Symbol, end - Day, end, minSize, DayMost, cancellationToken);
        return new PairBookWallsInternal([.. page.Select(wall => OrderBookTabs.Row(wall, now.Mid, second))], next, day.Count, dayMore);
    }
}
