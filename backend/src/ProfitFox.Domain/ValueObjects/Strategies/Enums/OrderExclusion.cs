namespace ProfitFox.Domain.ValueObjects.Strategies.Enums;

/// <summary>
///     Why an entry order gave no trade: the status of the calculation of its cycle, or <see cref="Period" /> for a trade
///     that would end after the end of the history the preview may read.
/// </summary>
public enum OrderExclusion
{
    Plan,
    Coverage,
    NoTrade,
    Funding,
    Period,

    /// <summary>
    ///     The order of a share came on a candle of the end of trading (change add-moex-shares).
    /// </summary>
    Session,

    /// <summary>
    ///     A short of a share that may not be shorted (change add-moex-shares).
    /// </summary>
    Short
}
