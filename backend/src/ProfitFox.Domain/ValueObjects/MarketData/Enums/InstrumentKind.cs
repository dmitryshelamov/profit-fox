namespace ProfitFox.Domain.ValueObjects.MarketData.Enums;

/// <summary>
///     The kind of a pair of the set of pairs: crypto, or a contract on a share, a fund, a commodity or a currency (spec
///     market-overview «Вид пары»); or a share of the set of shares, of MOEX (change add-moex-shares, spec market-overview «Вид
///     акции MOEX»): it is set by the exchange, not by the Bybit type.
/// </summary>
public enum InstrumentKind
{
    Crypto,
    Stock,
    Moex
}
