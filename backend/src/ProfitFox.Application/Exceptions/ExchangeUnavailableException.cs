namespace ProfitFox.Application.Exceptions;

/// <summary>
///     Bybit did not answer, answered HTTP 403 or 5xx, or the limit of requests is hit (design.md, decision 6): the call may
///     be repeated later; the API answers 503.
/// </summary>
public sealed class ExchangeUnavailableException(string message, Exception? inner = null) : ExchangeException(message, inner)
{
    /// <summary>
    ///     What the API tells the owner in place of «… не отвечает: попробуйте ещё раз позже.» when a repeat alone does not
    ///     help — the root file of T-Invest that does not read (change add-tinvest-accounts, fourth round); null for that text.
    /// </summary>
    public string? Detail { get; init; }
}
