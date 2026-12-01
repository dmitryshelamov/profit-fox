namespace ProfitFox.Domain.ValueObjects.Trades.Enums;

/// <summary>
///     The kind of a fill as the exchange marks it (<c>execType</c> of Bybit; design.md, decision 5): a trade, a liquidation
///     (<c>BustTrade</c>), an auto-deleveraging (<c>AdlTrade</c>), a payment of funding, or another kind.
/// </summary>
public enum ExchangeFillType
{
    Trade,
    Liquidation,
    Adl,
    Funding,
    Other,

    /// <summary>
    ///     An order of the broker marked as the forced close of the positions of the account (change take-moex-idea-trades,
    ///     design.md, decision 7).
    /// </summary>
    MarginCall
}
