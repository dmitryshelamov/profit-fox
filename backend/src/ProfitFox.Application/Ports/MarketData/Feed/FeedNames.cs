namespace ProfitFox.Application.Ports.MarketData.Feed;

/// <summary>
///     The names of the feeds a <see cref="FeedGap" /> or a <see cref="FeedResubscribed" /> tells: the minutes of the pairs
///     and, apart, those of the shares (change add-moex-shares, design.md, decision 8). A hole or a new subscription of the
///     feed of shares says nothing of the pairs.
/// </summary>
public static class FeedNames
{
    public const string Minutes = "minutes";

    public const string ShareMinutes = "share-minutes";
}
