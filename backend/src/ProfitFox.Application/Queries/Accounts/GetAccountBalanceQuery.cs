using MediatR;

using ProfitFox.Application.Commands.Accounts.Base;
using ProfitFox.Application.Contracts.Accounts;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Ports.Security;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Accounts;

/// <summary>
///     The money of the account free for a new position, read at its exchange now (spec exchange-accounts «Баланс по
///     запросу», «Баланс счёта Т-Инвест»); it is not kept anywhere.
/// </summary>
public sealed record GetAccountBalanceQuery(Guid Id) : IRequest<AccountBalanceInternal>;

/// <summary>
///     The secret or the token is decrypted for the calls of the exchange and let go with them. For Bybit the margin mode is
///     read again with the balance and kept in place of the one before: it can be changed at Bybit at any moment (design.md,
///     decision 11). For T-Invest (change add-tinvest-accounts, design.md, decision 3) the accounts of the token are read first
///     — the access may have changed —, then the free roubles, the margin trading and the tariff; the last two are kept. An
///     account the token no longer sees is answered at once: not read, with the reason, and not tradable — its nought is no
///     balance —, with the margin trading and the tariff kept before. The reader of T-Invest is built only for an account of
///     T-Invest: a reader that cannot be built breaks no account of Bybit.
/// </summary>
internal sealed class GetAccountBalanceQueryHandler(
    IExchangeAccountRepository accounts,
    IExchangeKeyInspector exchange,
    Lazy<ITInvestAccountReader> tinvest,
    ISecretProtector protector) : IRequestHandler<GetAccountBalanceQuery, AccountBalanceInternal>
{
    /// <exception cref="KeyNotFoundException">There is no account of the id.</exception>
    /// <exception cref="SecretUnreadableException">The secret or the token does not decrypt.</exception>
    /// <exception cref="ExchangeKeyRejectedException">The exchange does not take the key or the token any more.</exception>
    /// <exception cref="ExchangeUnavailableException">The exchange did not answer.</exception>
    /// <exception cref="ExchangeException">The exchange refused for another reason.</exception>
    /// <exception cref="BalanceRecountingException">T-Invest counts the limits of the account anew.</exception>
    public async Task<AccountBalanceInternal> Handle(GetAccountBalanceQuery request, CancellationToken cancellationToken)
    {
        ExchangeAccount account = await accounts.FindAsync(request.Id, cancellationToken)
                                  ?? throw new KeyNotFoundException($"There is no account {request.Id}.");
        ProtectedSecret secret = await accounts.SecretAsync(account.Id, cancellationToken)
                                 ?? throw new KeyNotFoundException($"There is no account {request.Id}.");
        if (account.Exchange == Exchange.TInvest)
        {
            return await TInvestAsync(account, secret, cancellationToken);
        }

        string revealed = protector.Reveal(account.Id, secret);
        decimal free = await exchange.FreeAsync(account.BybitKey, revealed, cancellationToken);
        string? mode = await exchange.MarginModeAsync(account.BybitKey, revealed, cancellationToken);
        await accounts.SetMarginModeAsync(account.Id, mode, cancellationToken);
        return new AccountBalanceInternal(free, mode);
    }

    private async Task<AccountBalanceInternal> TInvestAsync(ExchangeAccount account, ProtectedSecret secret, CancellationToken cancellationToken)
    {
        string token;
        try
        {
            token = protector.Reveal(account.Id, secret);
        }
        catch (SecretUnreadableException exception)
        {
            throw new SecretUnreadableException(account.Id, exception) { Exchange = Exchange.TInvest };
        }

        string number = account.BrokerAccount!;
        ITInvestAccountReader reader = tinvest.Value;
        BrokerAccountInfo? broker = (await reader.AccountsAsync(token, cancellationToken)).FirstOrDefault(seen => seen.Id == number);
        if (broker is null)
        {
            // The token no longer sees the account (spec «Счёт пропал у токена»): the broker would refuse every call about it,
            // so none is made; nothing is free to trade with this token, and what is kept stays as it was. The balance was
            // not read, and the answer says so: its nought must not be shown as roubles (third round of the review, finding 4).
            return new AccountBalanceInternal(0m, account.MarginMode, AccountBalanceInternal.Rub, account.Tariff, false, $"Токен больше не видит счёт {number}");
        }

        bool tradable = TInvestAccountRules.Check(broker) is null;
        TInvestFree free = await reader.FreeAsync(token, number, cancellationToken);
        string? margin = TInvestMargin.Kept(await reader.MarginAsync(token, number, cancellationToken));
        string? tariff = await reader.TariffAsync(token, cancellationToken);
        await accounts.SetMarginModeAsync(account.Id, margin, cancellationToken);
        await accounts.SetTariffAsync(account.Id, tariff, cancellationToken);
        if (free.Recounting)
        {
            throw new BalanceRecountingException();
        }

        return new AccountBalanceInternal(free.Rubles, margin, AccountBalanceInternal.Rub, tariff, tradable);
    }
}
