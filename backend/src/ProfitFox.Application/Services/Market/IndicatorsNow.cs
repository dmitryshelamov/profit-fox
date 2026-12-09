using ProfitFox.Domain.ValueObjects.Execution;
using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Services.Market;

/// <summary>
///     A side of a key level: the high or the low of a term.
/// </summary>
public enum LevelSide
{
    High,
    Low
}

/// <summary>
///     The term a level is the high or the low of, in days: 1, 7 or 30.
/// </summary>
public sealed record LevelMark(LevelSide Side, int Days);

/// <summary>
///     A key level: its price, its distance from the price now as a fraction, and the highs and lows it is — one price may
///     be the high of 7 and of 30 days.
/// </summary>
public sealed record KeyLevel(decimal Price, decimal Distance, IReadOnlyList<LevelMark> Marks);

/// <summary>
///     The order of the price and the daily SMA 50 and SMA 200.
/// </summary>
public enum SmaOrder
{
    /// <summary>The price over SMA 50 over SMA 200: «восходящий».</summary>
    Rising,

    /// <summary>The price under SMA 50 under SMA 200: «нисходящий».</summary>
    Falling,

    /// <summary>Any other: «смешанный».</summary>
    Mixed
}

/// <summary>
///     The key levels and «Индикаторы сейчас» of a pair counted from its candles (change redesign-pair-page, spec
///     pair-summary; design.md, decision 9): pure functions of the closed candles of 1h and 1d, of those of <c>BTCUSDT</c>
///     and of the daily points of open interest. An empty value is null.
/// </summary>
public static class IndicatorsNow
{
    public const int RsiPeriod = 14;

    public const int CommonHours = 240;

    public static IReadOnlyList<KeyLevel> Levels(IReadOnlyList<ClosedCandle> hours, decimal price)
    {
        throw new NotImplementedException();
    }

    public static decimal? Rsi(IReadOnlyList<decimal> closes, int period = RsiPeriod)
    {
        throw new NotImplementedException();
    }

    public static IReadOnlyList<ClosedCandle> FourHours(IReadOnlyList<ClosedCandle> hours)
    {
        throw new NotImplementedException();
    }

    public static IReadOnlyList<ClosedCandle> Weeks(IReadOnlyList<ClosedCandle> days)
    {
        throw new NotImplementedException();
    }

    public static decimal? Sma(IReadOnlyList<decimal> closes, int period)
    {
        throw new NotImplementedException();
    }

    public static SmaOrder? Order(decimal price, decimal? sma50, decimal? sma200)
    {
        throw new NotImplementedException();
    }

    public static decimal? Change(IReadOnlyList<ClosedCandle> candles, TimeSpan term)
    {
        throw new NotImplementedException();
    }

    public static (decimal? Correlation, decimal? Beta) AgainstBtc(IReadOnlyList<ClosedCandle> pairHours, IReadOnlyList<ClosedCandle> btcHours)
    {
        throw new NotImplementedException();
    }

    public static decimal? Volatility(IReadOnlyList<ClosedCandle> days)
    {
        throw new NotImplementedException();
    }

    public static decimal? InterestPlace(IReadOnlyList<OpenInterestPoint> days)
    {
        throw new NotImplementedException();
    }
}
