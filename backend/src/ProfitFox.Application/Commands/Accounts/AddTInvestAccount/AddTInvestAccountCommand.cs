using MediatR;

using ProfitFox.Domain.Entities.Accounts;

namespace ProfitFox.Application.Commands.Accounts.AddTInvestAccount;

/// <summary>
///     Adds an account of T-Invest by its name, the token and the number of the account at the broker (change
///     add-tinvest-accounts, spec exchange-accounts «Добавление аккаунта Т-Инвест»).
/// </summary>
public sealed record AddTInvestAccountCommand(string? Name, string? Token, string? BrokerAccount) : IRequest<ExchangeAccount>;
