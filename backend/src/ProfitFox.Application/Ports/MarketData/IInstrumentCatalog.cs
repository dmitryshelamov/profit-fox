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
    ///     their tickers, with their terms, ordered by ticker; a ticker that is the symbol of a pair is left out with a
    ///     warning. Empty, without asking the service, while the shares are off.
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The catalog did not answer.</exception>
    Task<IReadOnlyList<Instrument>> Shares(CancellationToken cancellation);
}
