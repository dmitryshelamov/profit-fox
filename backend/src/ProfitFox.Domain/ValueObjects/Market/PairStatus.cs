namespace ProfitFox.Domain.ValueObjects.Market;

/// <summary>
///     What the price and the open interest of a pair did over a term (change redesign-pair-page, spec pair-summary «Статус по
///     цене и OI»).
/// </summary>
public enum PairStatus
{
    /// <summary>
    ///     The price rose and the open interest rose: «набор лонгов».
    /// </summary>
    LongsOpening,

    /// <summary>
    ///     The price fell and the open interest rose: «набор шортов».
    /// </summary>
    ShortsOpening,

    /// <summary>
    ///     The price rose and the open interest fell: «закрытие шортов».
    /// </summary>
    ShortsClosing,

    /// <summary>
    ///     The price fell and the open interest fell: «закрытие лонгов».
    /// </summary>
    LongsClosing
}

/// <summary>
///     The rule of the status (change redesign-pair-page, design.md, decision 5): the windows of a pair and its summary of 24
///     hours read it.
/// </summary>
public static class PairStatuses
{
    /// <summary>
    ///     The least change, by its size and as a fraction, of the price and of the open interest that is a move: 0.1 %.
    /// </summary>
    public const decimal Threshold = 0.001m;

    /// <summary>
    ///     The status from the change of the price and the change of the open interest over the same term, as fractions; null
    ///     when either is empty or smaller than <see cref="Threshold" /> by its size.
    /// </summary>
    public static PairStatus? Of(decimal? priceChange, decimal? interestChange)
    {
        if (priceChange is not { } price || interestChange is not { } interest || Math.Abs(price) < Threshold || Math.Abs(interest) < Threshold)
        {
            return null;
        }

        return (price > 0, interest > 0) switch
        {
            (true, true) => PairStatus.LongsOpening,
            (false, true) => PairStatus.ShortsOpening,
            (true, false) => PairStatus.ShortsClosing,
            (false, false) => PairStatus.LongsClosing
        };
    }
}
