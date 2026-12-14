namespace ProfitFox.Application.Services.MarketData;

/// <summary>
///     The shares of T-Invest (change add-moex-shares, design.md, decisions 1, 3 and 10): whether they are on
///     (<c>MarketData:TInvest:Enabled</c>, off by default — the bench then works as before and never asks the market-data
///     service for shares or their schedule) and where their history starts (<c>Bench:TInvest:HistoryStart</c>; a year before
///     today when not set, the depth the market-data service keeps).
/// </summary>
public sealed record TInvestSettings(bool Enabled = false, DateTimeOffset? HistoryStart = null)
{
    /// <summary>
    ///     How deep the market-data service keeps the history of shares when no start is set.
    /// </summary>
    public static readonly TimeSpan DefaultDepth = TimeSpan.FromDays(365);

    /// <summary>
    ///     The start of the history of shares at <paramref name="now" />: the setting, or the start of the UTC day a year
    ///     before.
    /// </summary>
    public DateTimeOffset HistoryStartAt(DateTimeOffset now)
    {
        if (HistoryStart is { } start)
        {
            return start;
        }

        DateTimeOffset utc = (now - DefaultDepth).ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero);
    }
}
