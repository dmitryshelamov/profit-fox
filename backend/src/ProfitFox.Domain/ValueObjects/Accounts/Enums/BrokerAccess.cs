namespace ProfitFox.Domain.ValueObjects.Accounts.Enums;

/// <summary>
///     What a token of T-Invest may do with an account, as T-Invest names it for that token: everything, only read, or
///     nothing — an access T-Invest did not name is nothing.
/// </summary>
public enum BrokerAccess
{
    Full,
    ReadOnly,
    None
}
