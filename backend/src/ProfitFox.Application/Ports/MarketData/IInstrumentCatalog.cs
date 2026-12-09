using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Ports.MarketData;

/// <summary>
///     The set of pairs of the bench (spec market-history): linear Bybit perpetual contracts quoted in USDT that are listed
///     now, ordered by symbol. Delisted pairs are not there, so every report warns about survivors.
/// </summary>
public interface IInstrumentCatalog
{
    /// <exception cref="HistoryUnavailableException">The catalog did not answer.</exception>
    Task<IReadOnlyList<Instrument>> LinearUsdtPerpetuals(CancellationToken cancellation);

    /// <summary>
    ///     The set of shares (change add-moex-shares, spec market-history «Набор акций»): the listed shares of T-Invest under
    ///     their tickers, with their terms, ordered by ticker; a ticker that is one of <paramref name="pairs" /> — the symbols of
    ///     the set of pairs the caller holds — is left out with a warning. Empty, without asking the service, while the shares
    ///     are off. Only the catalog of shares is read (second round, finding 3).
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The catalog of shares did not answer.</exception>
    Task<IReadOnlyList<Instrument>> Shares(IReadOnlyCollection<string> pairs, CancellationToken cancellation);

    /// <summary>
    ///     The instruments of the coin of the USDT perpetual <paramref name="symbol" /> (change redesign-pair-page, design.md,
    ///     decision 10); null when the symbol is no listed USDT perpetual.
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The catalog did not answer.</exception>
    Task<CoinInstruments?> Coin(string symbol, CancellationToken cancellation)
    {
        throw new NotSupportedException("This catalog finds no coin.");
    }

    /// <summary>
    ///     The set of shares for a caller that holds no set of pairs: the pairs are read first, then the shares.
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The catalog did not answer.</exception>
    async Task<IReadOnlyList<Instrument>> Shares(CancellationToken cancellation)
    {
        return await Shares([.. (await LinearUsdtPerpetuals(cancellation)).Select(pair => pair.Symbol)], cancellation);
    }
}
