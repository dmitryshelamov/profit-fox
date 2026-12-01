namespace ProfitFox.Domain.Entities.Trades.Enums;

/// <summary>
///     Whether the fee of a fill is the fee of the exchange (change take-moex-idea-trades, design.md, decision 8): the broker
///     tells the fee of an order after its fills, so a fill of a share is written with an estimate by the rate of the risk set
///     until the fee comes.
/// </summary>
public enum FillFeeState
{
    /// <summary>
    ///     The fee the exchange told.
    /// </summary>
    Fact,

    /// <summary>
    ///     An estimate by the rate of the risk set: the fee of the broker is still to come.
    /// </summary>
    Estimated,

    /// <summary>
    ///     An estimate the broker did not confirm within three trading days: it stays in the result with a mark.
    /// </summary>
    Unconfirmed
}
