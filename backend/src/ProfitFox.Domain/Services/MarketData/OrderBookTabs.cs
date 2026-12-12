using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Domain.Services.MarketData;

/// <summary>
///     The counts of the tab «Стакан» (change add-pair-order-book, design.md, decision 3; spec pair-order-book).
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

    /// <summary>
    ///     The steps of the smallest size of a wall of a pair whose threshold is <paramref name="threshold" />.
    /// </summary>
    public static IReadOnlyList<BookStep> Steps(decimal threshold)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    ///     The status of a wall.
    /// </summary>
    public static WallStatus Status(BookWall wall)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    ///     A wall as the tab shows it, its distance from <paramref name="mid" /> and its age at <paramref name="now" />.
    /// </summary>
    public static BookWallRow Row(BookWall wall, decimal? mid, DateTimeOffset now)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    ///     The tab of <paramref name="book" /> for the step of <paramref name="multiplier" />.
    /// </summary>
    public static OrderBookTab Of(OrderBookNow book, int? multiplier, IReadOnlyList<BookWall>? lastHour)
    {
        throw new NotImplementedException();
    }
}
