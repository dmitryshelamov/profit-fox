using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     A wall of the order book as the market-data service tells it (change add-pair-order-book, design.md, decision 2): one
///     price level of a side that was worth at least the threshold of the pair, from when it started to when it ended, null
///     while it stands. The sizes are in coins: placed, remaining, filled by trades against it and cancelled, with how many
///     trades filled it.
/// </summary>
public sealed record BookWall(
    BookSide Side,
    decimal Price,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    WallEnd? End,
    decimal Placed,
    decimal Remaining,
    decimal Filled,
    decimal Cancelled,
    int Fills);

/// <summary>
///     A page of the history of walls, the latest start first, and the cursor of the next page, null after the last one.
/// </summary>
public sealed record BookWallPage(IReadOnlyList<BookWall> Walls, string? Next);
