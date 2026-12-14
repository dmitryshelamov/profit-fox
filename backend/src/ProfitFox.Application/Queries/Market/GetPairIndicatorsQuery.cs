using MediatR;

using ProfitFox.Application.Services.Market;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The key levels and «Индикаторы сейчас» of a pair and the place of its open interest in its year (change
///     redesign-pair-page, spec pair-summary «Обновление и ответ «Индикаторов сейчас»»): one answer.
/// </summary>
public sealed record GetPairIndicatorsQuery(string Symbol) : IRequest<PairIndicatorsInternal?>;

/// <summary>
///     The levels from the highest down, RSI 14 of <c>1h</c>, <c>4h</c>, <c>1D</c> and <c>1W</c>, the daily SMA 50 and SMA
///     200 with their distance from the price and their order, the pair against <c>BTCUSDT</c> — none on the page of
///     <c>BTCUSDT</c> and of a share —, the volatility and the place of the open interest — none for a share. An empty value
///     is null; <see cref="Loading" /> while the service loads the candles. Null for a pair outside the set.
/// </summary>
public sealed record PairIndicatorsInternal(
    bool Loading,
    decimal? Price,
    IReadOnlyList<KeyLevel> Levels,
    IReadOnlyList<RsiNowInternal> Rsi,
    AverageInternal? Sma50,
    AverageInternal? Sma200,
    SmaOrder? Order,
    AgainstBtcInternal? AgainstBtc,
    decimal? Volatility,
    decimal? InterestPlace)
{
    /// <summary>
    ///     Whether the answer lacks the open interest of the year or the candles of <c>BTCUSDT</c>, which still load or failed:
    ///     it is kept as briefly as a failure.
    /// </summary>
    public bool Partial { get; init; }

    /// <summary>
    ///     The place of the daily RSI in its year (spec «Место дневного RSI за год»); null for fewer than 30 values.
    /// </summary>
    public RsiPlace? RsiPlace { get; init; }

    /// <summary>
    ///     The volatility of a year of <c>BTCUSDT</c>, under that of the pair; none on the page of <c>BTCUSDT</c> and of a
    ///     share.
    /// </summary>
    public decimal? BtcVolatility { get; init; }

    /// <summary>
    ///     The days of a year of the volatility and of the place of RSI: 365, 252 trading days for a share (closing review of
    ///     group 11: the page takes its captions from here, not from the answer of the pair that may still load).
    /// </summary>
    public int YearDays { get; init; } = 365;
}

/// <summary>
///     RSI 14 of a timeframe: <c>1h</c>, <c>4h</c>, <c>1d</c> or <c>1w</c>.
/// </summary>
public sealed record RsiNowInternal(string Timeframe, decimal? Value);

/// <summary>
///     A daily average and the distance of the price from it, a fraction.
/// </summary>
public sealed record AverageInternal(decimal Value, decimal Distance);

/// <summary>
///     The pair against <c>BTCUSDT</c>: the differences of the changes of 7 and 30 days, fractions, and the correlation and
///     the beta of the hourly changes of 30 days.
/// </summary>
public sealed record AgainstBtcInternal(decimal? Change7d, decimal? Change30d, decimal? Correlation, decimal? Beta);
