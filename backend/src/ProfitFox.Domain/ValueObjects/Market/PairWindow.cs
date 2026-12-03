namespace ProfitFox.Domain.ValueObjects.Market;

/// <summary>
///     One window of the snapshot of a pair (change add-pair-window-stats, spec pair-windows «Окна снимка пары»): the minutes
///     opened in the <see cref="Hours" /> up to the last closed minute of the pair, that one included. A value the pair is
///     too young for, or the book has no data for, is null.
/// </summary>
/// <param name="Hours">The length of the window: 1, 4, 8, 12, 16, 20 or 24 hours.</param>
/// <param name="Change">
///     The change of the price as a fraction: the close of the last minute to the close of the minute a window before it, as
///     the change of the snapshot counts it.
/// </param>
/// <param name="Turnover">The sum of the turnover of the minutes of the window in the currency of the pair.</param>
/// <param name="Volume">The sum of the volume of the minutes of the window in coins (for a share as the feed tells it).</param>
/// <param name="BuyShare">
///     The share of the volume the buyers started as a fraction, over the minutes of the window that told it; null when those
///     minutes hold less than 90 % of the volume of the window, or the window has no volume.
/// </param>
/// <param name="OpenInterestChange">
///     The change of the open interest in coins as a fraction, from the point at the start of the window to the last one;
///     null for a share.
/// </param>
/// <param name="FundingSum">The sum of the rates of the funding payments in the window as a fraction; null for a share.</param>
public sealed record PairWindow(
    int Hours,
    decimal? Change,
    decimal? Turnover,
    decimal? Volume,
    decimal? BuyShare,
    decimal? OpenInterestChange,
    decimal? FundingSum)
{
    /// <summary>
    ///     The lengths of the windows of a snapshot in hours, shortest first.
    /// </summary>
    public static readonly IReadOnlyList<int> Lengths = [1, 4, 8, 12, 16, 20, 24];
}
