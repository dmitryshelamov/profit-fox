using MediatR;

using ProfitFox.Application.Commands.Accounts.Base;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Ports.Security;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Commands.Accounts.AddTInvestAccount;

/// <summary>
///     The order of change add-tinvest-accounts, design.md, decision 3: the rules of the fields, without the network; the
///     accounts the token sees, asked anew — the access may have changed since they were shown; the rules of the account; its
///     margin trading; the tariff; the encryption of the token; the write. A taken name or account at the broker is found by
///     the unique index at the write, so two additions of one account at once do not both pass. A refusal or a broker that did
///     not answer saves nothing. The reader of T-Invest is built once the fields pass.
/// </summary>
internal sealed class AddTInvestAccountCommandHandler(
    IExchangeAccountRepository accounts,
    Lazy<ITInvestAccountReader> reader,
    ISecretProtector protector,
    TimeProvider time) : IRequestHandler<AddTInvestAccountCommand, ExchangeAccount>
{
    /// <exception cref="AccountRequestException">A field or the account is refused, or the name or the account is taken.</exception>
    /// <exception cref="ExchangeKeyRejectedException">T-Invest does not take the token.</exception>
    /// <exception cref="ExchangeUnavailableException">T-Invest did not answer.</exception>
    /// <exception cref="ExchangeException">T-Invest refused for another reason.</exception>
    public async Task<ExchangeAccount> Handle(AddTInvestAccountCommand request, CancellationToken cancellationToken)
    {
        List<AccountProblem> problems = TInvestAccountRules.CheckFields(request.Name, request.Token, request.BrokerAccount);
        if (problems.Count > 0)
        {
            throw new AccountRequestException(problems);
        }

        string name = request.Name!.Trim();
        string token = request.Token!.Trim();
        string number = request.BrokerAccount!.Trim();
        ITInvestAccountReader tinvest = reader.Value;

        BrokerAccountInfo broker = (await tinvest.AccountsAsync(token, cancellationToken)).FirstOrDefault(account => account.Id == number)
                                   ?? throw new AccountRequestException([TInvestAccountRules.Unseen(number)]);
        if (TInvestAccountRules.Check(broker) is { } refused)
        {
            throw new AccountRequestException([refused]);
        }

        // The margin trading and the tariff are kept with the account (design.md, decisions 1 and 3); a broker that did not
        // answer saves nothing.
        string? margin = TInvestMargin.Kept(await tinvest.MarginAsync(token, number, cancellationToken));
        string? tariff = await tinvest.TariffAsync(token, cancellationToken);

        // The database keeps a moment to the microsecond: the account is answered with the moment it is read back with.
        DateTimeOffset now = time.GetUtcNow();
        var account = new ExchangeAccount(
            Guid.NewGuid(),
            name,
            null,
            null,
            now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)),
            margin,
            Exchange: Exchange.TInvest,
            BrokerAccount: number,
            BrokerAccountName: broker.Name,
            Tariff: tariff);
        ProtectedSecret protectedToken = protector.Protect(account.Id, token);
        if (await accounts.AddAsync(account, protectedToken, cancellationToken))
        {
            return account;
        }

        IReadOnlyList<ExchangeAccount> all = await accounts.AllAsync(cancellationToken);
        if (all.Any(other => string.Equals(other.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new AccountRequestException([AccountRules.TakenName(name)]);
        }

        ExchangeAccount? same = all.FirstOrDefault(other => other.BrokerAccount == number);
        throw new AccountRequestException([same is null ? AccountRules.TakenName(name) : TInvestAccountRules.TakenAccount(same.Name)]);
    }
}
