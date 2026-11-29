namespace ProfitFox.Domain.ValueObjects.Accounts.Enums;

/// <summary>
///     The status of an account of T-Invest: new, being opened; open; closed; or one T-Invest did not name.
/// </summary>
public enum BrokerAccountStatus
{
    New,
    Open,
    Closed,
    Unknown
}
