namespace ProfitFox.Tests.Integration.MarketData;

/// <summary>
///     A stored minute of liquidations of the fake market-data service (change redesign-pair-page, task 5.2): the turnover of
///     the liquidated longs and shorts in USDT, how many of each, and whether the service heard the minute wholly. The volume
///     is the turnover at a price of 100.
/// </summary>
public sealed record FakeLiquidation(DateTimeOffset Minute, decimal Longs, decimal Shorts, int LongCount = 1, int ShortCount = 1, bool Valid = true);
