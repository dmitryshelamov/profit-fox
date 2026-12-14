using ProfitFox.Domain.ValueObjects.Market;

namespace ProfitFox.Domain.ValueObjects.Lists;

/// <summary>
///     A row of the list of the market: the snapshot of the pair and its open ideas, newest first.
/// </summary>
public sealed record MarketPairRow(MarketPair Pair, IReadOnlyList<IdeaBadge> Ideas)
{
    /// <summary>
    ///     The last event of the pump of the pair not older than the showing of the settings (change add-pump-events); null
    ///     without one.
    /// </summary>
    public PumpBadge? Pump { get; init; }
}

/// <summary>
///     An event of the pump as a row of the market shows it: its moment, its price and its rise as a fraction.
/// </summary>
public sealed record PumpBadge(DateTimeOffset Moment, decimal Price, decimal Rise);

/// <summary>
///     An open idea as a row of the market shows it: its strategy, timeframe and side.
/// </summary>
public sealed record IdeaBadge(string Strategy, string Timeframe, string Side);
