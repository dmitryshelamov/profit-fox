using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.ValueObjects.Accounts;

namespace ProfitFox.Application.Ports.Exchange;

/// <summary>
///     Reads the broker T-Invest with the token of an account (change add-tinvest-accounts, design.md, decision 2): the accounts
///     the token sees, whether the margin trading of an account is on, the roubles of an account free for a new position and
///     the tariff of the owner. No call changes anything at the broker. The token comes with each call and is let go with it.
/// </summary>
public interface ITInvestAccountReader
{
    /// <summary>
    ///     The accounts the token sees, with what the token may do with each.
    /// </summary>
    /// <exception cref="ExchangeKeyRejectedException">T-Invest does not take the token.</exception>
    /// <exception cref="ExchangeUnavailableException">T-Invest did not answer in time, is unavailable or the limit is hit.</exception>
    /// <exception cref="ExchangeException">T-Invest refused the call for another reason.</exception>
    Task<IReadOnlyList<BrokerAccountInfo>> AccountsAsync(string token, CancellationToken cancellationToken);

    /// <summary>
    ///     Whether the margin trading of the account is on: T-Invest gives its margin attributes, refuses them as not available,
    ///     or refuses them for a reason the bench does not know.
    /// </summary>
    /// <exception cref="ExchangeKeyRejectedException">T-Invest does not take the token.</exception>
    /// <exception cref="ExchangeUnavailableException">T-Invest did not answer in time, is unavailable or the limit is hit.</exception>
    Task<MarginTrading> MarginAsync(string token, string brokerAccount, CancellationToken cancellationToken);

    /// <summary>
    ///     The roubles of the account free for a new position — its roubles less the blocked ones —, or that the broker is
    ///     counting the limits of the account anew.
    /// </summary>
    /// <exception cref="ExchangeKeyRejectedException">T-Invest does not take the token.</exception>
    /// <exception cref="ExchangeUnavailableException">T-Invest did not answer in time, is unavailable or the limit is hit.</exception>
    /// <exception cref="ExchangeException">T-Invest refused the call, or sent no roubles of the account.</exception>
    Task<TInvestFree> FreeAsync(string token, string brokerAccount, CancellationToken cancellationToken);

    /// <summary>
    ///     The tariff of the owner of the token as T-Invest names it; null when it names none.
    /// </summary>
    /// <exception cref="ExchangeKeyRejectedException">T-Invest does not take the token.</exception>
    /// <exception cref="ExchangeUnavailableException">T-Invest did not answer in time, is unavailable or the limit is hit.</exception>
    /// <exception cref="ExchangeException">T-Invest refused the call for another reason.</exception>
    Task<string?> TariffAsync(string token, CancellationToken cancellationToken);
}

/// <summary>
///     Whether the margin trading of an account of T-Invest is on (design.md, decision 2): on, off, or not known from the
///     answer of T-Invest.
/// </summary>
public enum MarginTrading
{
    Enabled,
    Disabled,
    Unknown
}

/// <summary>
///     The roubles of an account of T-Invest free for a new position; while the broker counts the limits of the account anew
///     (<see cref="Recounting" />), there is no number, and the request is to be repeated.
/// </summary>
public sealed record TInvestFree(decimal Rubles, bool Recounting = false)
{
    /// <summary>
    ///     The answer while the broker counts the limits anew: no number.
    /// </summary>
    public static TInvestFree LimitsLoading { get; } = new TInvestFree(0m, true);
}
