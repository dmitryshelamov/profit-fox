using System.Text.Json.Serialization;

namespace ProfitFox.Presentation.Contracts.Market;

/// <summary>
///     The key levels and «Индикаторы сейчас» of a pair (change redesign-pair-page, spec pair-summary «Обновление и ответ
///     «Индикаторов сейчас»»): the price they are counted at, the levels from the highest down, RSI 14 of four timeframes,
///     the daily SMA 50 and SMA 200 with their order (<c>rising</c>, <c>falling</c>, <c>mixed</c>), the pair against
///     <c>BTCUSDT</c>, the volatility and the place of the open interest in its year. An empty value comes as null (spec «Обновление и ответ «Индикаторов
///     сейчас»»), not left out as elsewhere; a share and
///     the page of <c>BTCUSDT</c> have nothing against <c>BTCUSDT</c>, a share no place of its open interest.
/// </summary>
public sealed record PairIndicatorsResponse(
    string Symbol,
    bool Loading,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Price,
    IReadOnlyList<KeyLevelResponse> Levels,
    IReadOnlyList<RsiNowResponse> Rsi,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] AverageResponse? Sma50,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] AverageResponse? Sma200,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Order,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] AgainstBtcResponse? AgainstBtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Volatility,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? InterestPlace)
{
    /// <summary>
    ///     The place of the daily RSI in its year (spec «Место дневного RSI за год»), null for fewer than 30 values.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public RsiPlaceResponse? RsiPlace { get; init; }

    /// <summary>
    ///     The volatility of a year of <c>BTCUSDT</c>, a fraction; null on the page of <c>BTCUSDT</c> and of a share.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double? BtcVolatility { get; init; }

    /// <summary>
    ///     The days of a year of the volatility and of the place of RSI: 365, 252 trading days for a share.
    /// </summary>
    public int YearDays { get; init; } = 365;
}

/// <summary>
///     The share of the daily values of RSI of the days before below the current one, a fraction, how many such days there
///     were and how many make a year: 365, 252 trading days for a share.
/// </summary>
public sealed record RsiPlaceResponse(double Share, int Days, int Year)
{
    /// <summary>
    ///     The whole percent of the share, rounded down by whole numbers on the server.
    /// </summary>
    public int Percent { get; init; }
}

/// <summary>
///     A key level: its price, its distance from the price, a fraction, and what it is — <c>high</c> or <c>low</c> of 1, 7
///     or 30 days, several for one price.
/// </summary>
public sealed record KeyLevelResponse(double Price, double Distance, IReadOnlyList<LevelMarkResponse> Marks);

/// <summary>
///     What a level is: the <c>high</c> or the <c>low</c> of 1, 7 or 30 days.
/// </summary>
public sealed record LevelMarkResponse(string Side, int Days);

/// <summary>
///     RSI 14 of <c>1h</c>, <c>4h</c>, <c>1d</c> or <c>1w</c>.
/// </summary>
public sealed record RsiNowResponse(string Timeframe, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Value);

/// <summary>
///     A daily average and the distance of the price from it, a fraction.
/// </summary>
public sealed record AverageResponse(double Value, double Distance);

/// <summary>
///     The pair against <c>BTCUSDT</c>: the differences of the changes of 7 and 30 days, fractions, the correlation and the
///     beta of the hourly changes of 30 days.
/// </summary>
public sealed record AgainstBtcResponse(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Change7d,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Change30d,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Correlation,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Beta);
