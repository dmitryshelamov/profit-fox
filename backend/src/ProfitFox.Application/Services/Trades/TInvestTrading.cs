namespace ProfitFox.Application.Services.Trades;

/// <summary>
///     The switches and the numbers of the trades on the shares at T-Invest, <c>Trading:TInvest</c> of the host (change
///     take-moex-idea-trades, design.md, decisions 3, 8 and 17). Both switches are off by default and are not changed from the
///     site: the trades in roubles and the shorts on a margin account are the word of the owner said on the server.
/// </summary>
public sealed class TInvestTrading
{
    /// <summary>
    ///     Whether an entry into an idea of a share is possible. Off, the open trades on the shares are still led to their end.
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>
    ///     Whether a short on a share is possible; it does not act without <see cref="Enabled" />.
    /// </summary>
    public bool Shorts { get; init; }

    /// <summary>
    ///     How long the word of the broker on the trading of a share is kept (design.md, decision 3).
    /// </summary>
    public TimeSpan StatusCache { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    ///     How often the state of a done order is read for its fee after the first minute, until the end of its trading day
    ///     (design.md, decision 8).
    /// </summary>
    public TimeSpan FeeRecheck { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    ///     How many answers «a repeat of the key» in a row, with the account read and no such stop order at the broker, give the
    ///     key of a stop order up (design.md, «Решения сессии»; not confirmed by the owner).
    /// </summary>
    public int DuplicateLimit { get; init; } = 3;

    /// <summary>
    ///     Whether a short on a share may go now.
    /// </summary>
    public bool ShortsOn => Enabled && Shorts;
}
