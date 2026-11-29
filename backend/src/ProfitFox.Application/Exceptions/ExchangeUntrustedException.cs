namespace ProfitFox.Application.Exceptions;

/// <summary>
///     The secure connection to the exchange failed on the certificate of its server: the bench does not trust its chain or its
///     name (change add-tinvest-accounts, second round of the review, finding 2). Not a broker that does not answer: a repeat
///     does not help until the root of the chain is trusted; the API answers 502 and names the root file.
/// </summary>
public sealed class ExchangeUntrustedException(string message, Exception? inner = null) : ExchangeException(message, inner);
