namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     The liquidations of a pair over a minute or an interval that opens at <see cref="Time" /> (change redesign-pair-page,
///     spec pair-liquidations «Источник ликвидаций»): those of longs and those of shorts apart. <see cref="Valid" /> is false
///     when the market-data service heard a minute of it not wholly (spec «Неполные минуты»): the sums are then what it heard.
/// </summary>
public sealed record LiquidationSum(DateTimeOffset Time, LiquidationSide Longs, LiquidationSide Shorts, bool Valid);

/// <summary>
///     The liquidations of one side: the volume in coins, the turnover in the quote currency (USDT for a pair of USDT), and how
///     many there were.
/// </summary>
public sealed record LiquidationSide(decimal Volume, decimal Turnover, int Count)
{
    /// <summary>
    ///     No liquidation.
    /// </summary>
    public static readonly LiquidationSide None = new LiquidationSide(0m, 0m, 0);
}
