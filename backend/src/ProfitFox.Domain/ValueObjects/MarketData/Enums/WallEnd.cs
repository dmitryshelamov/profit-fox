namespace ProfitFox.Domain.ValueObjects.MarketData.Enums;

/// <summary>
///     How a wall of the order book ended, as the market-data service tells it (change add-pair-order-book, spec pair-order-book
///     «Статус стены»): eaten by trades at least as much as it was taken away, taken away more than eaten, out of the part of
///     the book Bybit shows, or not known because the book was not collected when it went.
/// </summary>
public enum WallEnd
{
    Filled,
    Cancelled,
    OutOfView,
    Lost
}
