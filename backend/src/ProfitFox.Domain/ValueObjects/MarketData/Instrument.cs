using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     An instrument of the market-data catalog: its id there, its symbol on the exchange and its kind (change
///     add-instrument-kind-filter, design.md, decision 2). An instrument made without a kind is crypto. A pair of the set of
///     pairs trades on Bybit in USDT; a share of the set of shares (change add-moex-shares, design.md, decision 1) trades on
///     T-Invest in roubles under its ticker, of the kind <see cref="InstrumentKind.Moex" />, with its <see cref="Share" />
///     terms.
/// </summary>
public sealed record Instrument(string Id, string Symbol, InstrumentKind Kind = InstrumentKind.Crypto)
{
    public Exchange Exchange { get; init; } = Exchange.Bybit;

    /// <summary>
    ///     The terms of a share; null for a pair.
    /// </summary>
    public ShareTerms? Share { get; init; }

    /// <summary>
    ///     The currency of its prices and turnover: <c>USDT</c> for a pair, <c>RUB</c> for a share.
    /// </summary>
    public string Currency => Currencies.Of(Exchange);

    /// <summary>
    ///     A share of T-Invest with its terms.
    /// </summary>
    public static Instrument ShareOf(string id, string ticker, ShareTerms terms)
    {
        return new Instrument(id, ticker, InstrumentKind.Moex) { Exchange = Exchange.TInvest, Share = terms };
    }
}
