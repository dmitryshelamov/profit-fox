using ProfitFox.Domain.ValueObjects.Accounts.Enums;

namespace ProfitFox.Domain.ValueObjects.Accounts;

/// <summary>
///     An account a token of T-Invest sees (change add-tinvest-accounts, design.md, decision 2; spec exchange-accounts «Счета
///     токена Т-Инвест»): its number and name at the broker, its kind, its status and what the token may do with it.
/// </summary>
public sealed record BrokerAccountInfo(string Id, string Name, BrokerAccountKind Kind, BrokerAccountStatus Status, BrokerAccess Access);
