namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     The long/short ratio of a pair at a time (change redesign-pair-page, spec pair-long-short «Источник доли лонгов»): the
///     shares of the accounts of the exchange holding the pair that were net long and net short, fractions; a point every
///     five minutes. It counts accounts, not the size of their positions.
/// </summary>
public sealed record LongShortPoint(DateTimeOffset Time, decimal Long, decimal Short);
