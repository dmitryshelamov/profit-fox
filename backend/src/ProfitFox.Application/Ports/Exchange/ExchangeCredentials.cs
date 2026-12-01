using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Application.Ports.Exchange;

/// <summary>
///     The key of an account and its decrypted secret, for the calls of the exchange (change take-idea-trades). A record
///     would print the secret: <see cref="ToString" /> names the key only.
/// </summary>
public sealed class ExchangeCredentials(string apiKey, string secret, MarketExchange exchange = MarketExchange.Bybit, string? brokerAccount = null)
{
    /// <summary>
    ///     The credentials of an account of T-Invest (change take-moex-idea-trades, design.md, decision 1): no key, the token
    ///     as the secret and the number of the account at the broker.
    /// </summary>
    public static ExchangeCredentials TInvest(string token, string brokerAccount)
    {
        return new ExchangeCredentials("", token, MarketExchange.TInvest, brokerAccount);
    }

    /// <summary>
    ///     The exchange of the account.
    /// </summary>
    public MarketExchange Exchange { get; } = exchange;

    /// <summary>
    ///     The number of the account at the broker; null on Bybit.
    /// </summary>
    public string? BrokerAccount { get; } = brokerAccount;

    public string ApiKey { get; } = apiKey;

    public string Secret { get; } = secret;

    public override string ToString()
    {
        return Exchange == MarketExchange.TInvest ? $"account {BrokerAccount}" : $"key {ApiKey}";
    }
}
