using System.Globalization;

using ProfitFox.Domain.ValueObjects.Execution;

namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     A candle as the market-data service tells it: prices and volumes as decimal text, exactly as stored. A candle of a
///     share assembled in a window of the trading calendar (change add-moex-shares, design.md, decision 6) has its own
///     <see cref="CloseTime" />: the window that does not fit before the end of the closing auction ends with it.
/// </summary>
public sealed record HistoryCandle(
    DateTimeOffset OpenTime,
    string Open,
    string High,
    string Low,
    string Close,
    string Volume,
    string? Turnover,
    string? BuyVolume)
{
    /// <summary>
    ///     The end of the window of the candle when it is not its open plus its interval; null for a candle of the service.
    /// </summary>
    public DateTimeOffset? CloseTime { get; init; }

    public bool HasTrades => Parse(Volume) > 0;

    public ClosedCandle ToClosedCandle(TimeSpan interval)
    {
        return new ClosedCandle(OpenTime, CloseTime ?? OpenTime + interval, Parse(Open), Parse(High), Parse(Low), Parse(Close), Parse(Volume), BuyVolume is null ? null : Parse(BuyVolume));
    }

    private static decimal Parse(string text)
    {
        return decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
