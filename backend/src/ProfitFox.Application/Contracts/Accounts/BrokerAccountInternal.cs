using ProfitFox.Domain.ValueObjects.Accounts;

namespace ProfitFox.Application.Contracts.Accounts;

/// <summary>
///     An account a token of T-Invest sees (change add-tinvest-accounts, spec exchange-accounts «Счета токена Т-Инвест»): the
///     account as T-Invest gives it and why it cannot be an account of the bench — null when it can.
/// </summary>
public sealed record BrokerAccountInternal(BrokerAccountInfo Account, AccountProblem? Refusal)
{
    public bool Suitable => Refusal is null;
}
