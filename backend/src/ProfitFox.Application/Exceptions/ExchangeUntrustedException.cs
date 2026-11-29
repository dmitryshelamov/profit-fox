namespace ProfitFox.Application.Exceptions;

/// <summary>
///     The secure connection to the exchange failed on the certificate of its server: the bench does not trust its chain or its
///     name (change add-tinvest-accounts, second round of the review, finding 2). Not a broker that does not answer: a repeat
///     does not help until the cause is gone; the API answers 502 and tells the <see cref="Problem" /> — the root file only
///     when the root is what is missing (fourth round).
/// </summary>
public sealed class ExchangeUntrustedException(string message, Exception? inner = null) : ExchangeException(message, inner)
{
    /// <summary>
    ///     What was wrong with the certificate of the server, which the API tells the owner.
    /// </summary>
    public CertificateProblem Problem { get; init; } = CertificateProblem.UntrustedRoot;
}

/// <summary>
///     Why the bench did not take the certificate of the server of an exchange (change add-tinvest-accounts, fourth round).
/// </summary>
public enum CertificateProblem
{
    /// <summary>
    ///     The chain ends at a root the bench does not trust, or is not complete: the root file can cure it.
    /// </summary>
    UntrustedRoot,

    /// <summary>
    ///     The name of the certificate is not the one of the address the bench called.
    /// </summary>
    NameMismatch,

    /// <summary>
    ///     The certificate or one of its chain has ended or has not begun.
    /// </summary>
    Dates,

    /// <summary>
    ///     Anything else — no certificate, a signature or a use that does not hold: the journal tells it.
    /// </summary>
    Other
}
