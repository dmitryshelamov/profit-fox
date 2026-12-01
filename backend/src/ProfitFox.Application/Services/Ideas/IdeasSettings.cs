using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Services.Ideas;

/// <summary>
///     The <c>Ideas</c> section of the settings of the Worker (change add-ideas-and-market, design.md, decision 7): how many
///     pairs of one side on one candle of a timeframe make a burst — the thresholds of v2 by default.
/// </summary>
public sealed class IdeasSettings
{
    /// <summary>
    ///     The text of the built-in label.
    /// </summary>
    public const string BurstLabel = "⚡ всплеск";

    public Dictionary<string, int> Burst { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["5m"] = 60,
        ["15m"] = 25,
        ["1h"] = 8,
        ["4h"] = 4,
        ["1d"] = 4
    };

    /// <summary>
    ///     The thresholds of the burst of the ideas of shares, <c>Ideas:TInvest:Burst</c> (change add-moex-ideas, design.md,
    ///     decision 6): the set of shares is about a third of that of the pairs.
    /// </summary>
    public ShareIdeasSettings TInvest { get; init; } = new ShareIdeasSettings();

    /// <summary>
    ///     The threshold of <paramref name="timeframe" />; a timeframe without one never makes a burst.
    /// </summary>
    public int BurstOf(TimeSpan timeframe)
    {
        return Burst.TryGetValue(Timeframes.Name(timeframe), out int threshold) ? threshold : int.MaxValue;
    }

    /// <summary>
    ///     The threshold of <paramref name="timeframe" /> on <paramref name="exchange" />: the ideas of the pairs and of the
    ///     shares count apart (spec idea-labels «Всплеск по акциям»).
    /// </summary>
    public int BurstOf(TimeSpan timeframe, Domain.ValueObjects.MarketData.Enums.Exchange exchange)
    {
        return exchange == Domain.ValueObjects.MarketData.Enums.Exchange.TInvest
            ? TInvest.Burst.TryGetValue(Timeframes.Name(timeframe), out int threshold) ? threshold : int.MaxValue
            : BurstOf(timeframe);
    }
}

/// <summary>
///     The <c>Ideas:TInvest</c> section (change add-moex-ideas): the thresholds of the burst of the ideas of shares.
/// </summary>
public sealed class ShareIdeasSettings
{
    public Dictionary<string, int> Burst { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["5m"] = 20,
        ["15m"] = 8,
        ["1h"] = 4,
        ["4h"] = 3
    };
}
