using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Exceptions;

/// <summary>
///     Bybit refused a call (change add-exchange-accounts, design.md, decision 6), with the reason Bybit gave; the API answers
///     502. The message never has the key, the secret or the whole answer of Bybit. A refusal of T-Invest (change
///     add-tinvest-accounts) is one of these with <see cref="Exchange" /> T-Invest, and never has the token or the text of the
///     broker.
/// </summary>
public class ExchangeException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>
    ///     The exchange that refused, which the API names in its answer.
    /// </summary>
    public Exchange Exchange { get; init; } = Exchange.Bybit;
}
