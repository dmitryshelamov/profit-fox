namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     The open interest of a pair over an interval that opens at <see cref="Time" />, in coins of its base asset (change
///     redesign-pair-page, spec pair-indicators «OI свечами»): the open is the last point before the interval, the close the
///     last point inside it, the high and the low over the open and the points inside.
/// </summary>
public sealed record OpenInterestCandle(DateTimeOffset Time, decimal Open, decimal High, decimal Low, decimal Close);
