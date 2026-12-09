using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Services.Market;

/// <summary>
///     The open interest as candles (change redesign-pair-page, spec pair-indicators «OI свечами»).
/// </summary>
public static class OpenInterestCandles
{
    /// <summary>
    ///     The candles of the intervals of <paramref name="interval" /> from <paramref name="from" /> that have a point inside.
    /// </summary>
    public static IReadOnlyList<OpenInterestCandle> Of(IEnumerable<OpenInterestPoint> points, TimeSpan interval, DateTimeOffset from)
    {
        throw new NotImplementedException();
    }
}
