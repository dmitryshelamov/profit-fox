using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.Services.MarketData;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     A page of the history of walls of a pair (change add-pair-order-book, design.md, decision 4; spec pair-order-book
///     «Таблица «Открытые / История»»): the walls that stood in the last 90 days, placed at least for the step asked — the
///     step goes to the service as its least turnover —, from the latest start back, 50 a page; the service is read on from
///     its cursor until the page and one wall after it are held. Each wall is told as the tab shows it, its distance from the
///     mid of the book now. How many walls stood in the last 24 hours is the size of the first answer of the service for
///     them, at most 1000; a second answer is not read for the number. A share of MOEX has no history.
/// </summary>
internal sealed class GetPairBookWallsQueryHandler(ChartPairs pairs, PairBookReads reads, TimeProvider time)
    : IRequestHandler<GetPairBookWallsQuery, PairBookWallsInternal?>
{
    // How far back the history goes: what the service keeps.
    private static readonly TimeSpan Kept = TimeSpan.FromDays(90);

    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    // The walls of 24 hours one answer of the service gives at most.
    private const int DayMost = 1000;

    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public async Task<PairBookWallsInternal?> Handle(GetPairBookWallsQuery request, CancellationToken cancellationToken)
    {
        if (await pairs.Find(request.Symbol, cancellationToken) is not { } pair || pair.Exchange == Exchange.TInvest)
        {
            return null;
        }

        int page = Math.Max(1, request.Page);
        const int Size = GetPairBookWallsQuery.PageSize;
        OrderBookNow now = await reads.Now(pair.Id, request.Symbol, cancellationToken);
        decimal? minSize = OrderBookTabs.MinSize(now.WallThreshold, request.Step);
        DateTimeOffset clock = time.GetUtcNow();
        var second = new DateTimeOffset(clock.UtcTicks - (clock.UtcTicks % TimeSpan.TicksPerSecond), TimeSpan.Zero);
        // One window for the 15 seconds its read is kept (second review, finding D).
        DateTimeOffset to = PairBookReads.WindowEnd(clock);
        (IReadOnlyList<BookWall> walls, bool more) = await reads.Walls(pair.Id, request.Symbol, to - Kept, to, minSize, (page * Size) + 1, cancellationToken);
        (IReadOnlyList<BookWall> day, bool dayMore) = await reads.Walls(pair.Id, request.Symbol, to - Day, to, minSize, DayMost, cancellationToken);
        IReadOnlyList<BookWallRow> items = [.. walls.Skip((page - 1) * Size).Take(Size).Select(wall => OrderBookTabs.Row(wall, now.Mid, second))];
        return new PairBookWallsInternal(page, items, walls.Count > page * Size || more, day.Count, dayMore);
    }
}
