using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Domain.Services.MarketData;

/// <summary>
///     The counts of the tab «Стакан» (change add-pair-order-book, design.md, decision 3; spec pair-order-book): the steps of
///     the smallest size of a wall, the bands with the reach of the book, the tiles and the rows of the walls. The page only
///     formats them, so the rule is one.
/// </summary>
public static class OrderBookTabs
{
    /// <summary>
    ///     The multipliers of the threshold of a pair that give the steps of the smallest size of a wall.
    /// </summary>
    public static readonly IReadOnlyList<int> Multipliers = [1, 2, 5, 10];

    /// <summary>
    ///     The bands of the tab, in percents from the mid.
    /// </summary>
    public static readonly IReadOnlyList<decimal> Bands = [0.5m, 1m, 2m, 5m];

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    /// <summary>
    ///     The steps of the smallest size of a wall of a pair whose threshold is <paramref name="threshold" /> (spec «Наименьший
    ///     размер стены»): the threshold times 1, 2, 5 and 10, rounded to two significant digits.
    /// </summary>
    public static IReadOnlyList<BookStep> Steps(decimal threshold)
    {
        return [.. Multipliers.Select(multiplier => new BookStep(multiplier, TwoDigits(threshold * multiplier)))];
    }

    /// <summary>
    ///     The multiplier of the step asked: <paramref name="multiplier" /> when it is one of <see cref="Multipliers" />, the
    ///     first one otherwise.
    /// </summary>
    public static int Step(int? multiplier)
    {
        return multiplier is { } chosen && Multipliers.Contains(chosen) ? chosen : Multipliers[0];
    }

    /// <summary>
    ///     The smallest size of a wall of the step of <paramref name="multiplier" /> for the threshold
    ///     <paramref name="threshold" />, in USDT; null without a threshold.
    /// </summary>
    public static decimal? MinSize(decimal? threshold, int? multiplier)
    {
        int step = Step(multiplier);
        return threshold is { } value ? Steps(value).Single(item => item.Multiplier == step).Size : null;
    }

    /// <summary>
    ///     The status of a wall (spec «Статус стены»): it stands while it has no end, otherwise its end.
    /// </summary>
    public static WallStatus Status(BookWall wall)
    {
        return wall.End switch
        {
            null => WallStatus.Standing,
            WallEnd.Filled => WallStatus.Filled,
            WallEnd.Cancelled => WallStatus.Cancelled,
            WallEnd.OutOfView => WallStatus.OutOfView,
            WallEnd.Lost => WallStatus.Lost,
            _ => throw new ArgumentOutOfRangeException(nameof(wall), wall.End, "A wall ends in one of four ways.")
        };
    }

    /// <summary>
    ///     The size of a wall in USDT (spec «Наименьший размер стены»): what remains of an open wall, what was placed of an ended
    ///     one, times its price.
    /// </summary>
    public static decimal Size(BookWall wall)
    {
        return (wall.End is null ? wall.Remaining : wall.Placed) * wall.Price;
    }

    /// <summary>
    ///     A wall as the tab shows it: its distance from <paramref name="mid" />, null without one, and how long it stood — to
    ///     its end, or to <paramref name="now" /> while it stands. What remains of an ended wall is what remained of its order below
    ///     the size of a wall when it ended, as the service tells it, so placed = remaining + filled + cancelled (scenario
    ///     «Снятая стена», owner's word 2026-12-12).
    /// </summary>
    public static BookWallRow Row(BookWall wall, decimal? mid, DateTimeOffset now)
    {
        DateTimeOffset until = wall.EndedAt ?? now;
        return new BookWallRow(
            wall,
            Status(wall),
            Size(wall),
            mid is { } middle and > 0 ? (wall.Price - middle) / middle : null,
            Math.Max(0L, (long)(until - wall.StartedAt).TotalSeconds),
            wall.Placed * wall.Price,
            wall.Remaining * wall.Price,
            wall.Filled * wall.Price,
            wall.Cancelled * wall.Price);
    }

    /// <summary>
    ///     The tab of <paramref name="book" /> for the step of <paramref name="multiplier" />, the first one when it is not one of
    ///     <see cref="Multipliers" />: the four bands, and — when the book has a threshold — the steps, the open walls not
    ///     smaller than the step from the farthest ask to the farthest bid, the gap between the nearest ones and the tiles. The
    ///     counts of the hour come from <paramref name="lastHour" />, the walls of the history that stood in the last hour; null
    ///     leaves them empty.
    /// </summary>
    public static OrderBookTab Of(OrderBookNow book, int? multiplier, IReadOnlyList<BookWall>? lastHour)
    {
        int step = Step(multiplier);
        IReadOnlyList<BookBandView> bands = book.Time is null ? [] : [.. Bands.Select(percent => Band(book, percent))];
        if (book.Time is not { } time || book.WallThreshold is not { } threshold)
        {
            return new OrderBookTab(bands, [], step, null, null, null, []);
        }

        IReadOnlyList<BookStep> steps = Steps(threshold);
        decimal minSize = steps.Single(item => item.Multiplier == step).Size;
        decimal? mid = book.Mid;
        List<BookWallRow> rows =
        [
            .. book.Walls
                .Where(wall => wall.End is null)
                .Select(wall => Row(wall, mid, time))
                .Where(row => row.Size >= minSize)
                .OrderByDescending(row => row.Wall.Price)
        ];
        List<BookWallRow> asks = [.. rows.Where(row => row.Wall.Side == BookSide.Ask)];
        List<BookWallRow> bids = [.. rows.Where(row => row.Wall.Side == BookSide.Bid)];
        BookWallRow? nearestAsk = asks.Count == 0 ? null : asks[^1];
        BookWallRow? nearestBid = bids.Count == 0 ? null : bids[0];
        decimal bidSum = bids.Sum(row => row.Size);
        decimal askSum = asks.Sum(row => row.Size);
        int? bidShare = bidSum + askSum > 0 ? (int)Math.Round(100 * bidSum / (bidSum + askSum), MidpointRounding.AwayFromZero) : null;
        BookWallRow? largest = rows.Count == 0 ? null : rows.OrderByDescending(row => row.Size).ThenBy(row => row.Wall.StartedAt).First();
        int? placed = null;
        int? cancelled = null;
        if (lastHour is not null)
        {
            List<BookWall> large = [.. lastHour.Where(wall => wall.Placed * wall.Price >= minSize)];
            placed = large.Count(wall => wall.StartedAt > time - Hour);
            cancelled = large.Count(wall => wall.End == WallEnd.Cancelled && wall.EndedAt > time - Hour);
        }

        var tiles = new BookTiles(bidShare, 100 - bidShare, bidSum, askSum, nearestAsk, nearestBid, largest, rows.Count, placed, cancelled);
        decimal? gap = nearestAsk is not null && nearestBid is not null && mid is { } middle and > 0 ? (nearestAsk.Wall.Price - nearestBid.Wall.Price) / middle : null;
        return new OrderBookTab(bands, steps, step, minSize, tiles, gap, rows);
    }

    /// <summary>
    ///     The band of <paramref name="percent" /> % of <paramref name="book" />, with the reach of the book where it does not
    ///     reach the band; null for a book that is not collected.
    /// </summary>
    public static BookBandView? BandOf(OrderBookNow book, decimal percent)
    {
        return book.Time is null ? null : Band(book, percent);
    }

    // A band of the tab: its numbers, or the reach of the side that does not reach it — the shorter one when neither does.
    private static BookBandView Band(OrderBookNow book, decimal percent)
    {
        BookBand? band = book.Bands.FirstOrDefault(item => item.Percent == percent);
        decimal? bid = band?.Bid;
        decimal? ask = band?.Ask;
        decimal?[] edges = [bid is null ? book.BidReach : null, ask is null ? book.AskReach : null];
        decimal? reach = edges.Where(value => value is not null).Min();
        return new BookBandView(percent, bid, ask, reach);
    }

    // A positive amount rounded to two significant digits: 812 400 is 810 000, 4 062 000 is 4 100 000.
    private static decimal TwoDigits(decimal amount)
    {
        if (amount <= 0)
        {
            return 0m;
        }

        decimal scale = 1m;
        while (amount / scale >= 100m)
        {
            scale *= 10m;
        }

        while (amount / scale < 10m)
        {
            scale /= 10m;
        }

        return Math.Round(amount / scale, MidpointRounding.AwayFromZero) * scale;
    }
}
