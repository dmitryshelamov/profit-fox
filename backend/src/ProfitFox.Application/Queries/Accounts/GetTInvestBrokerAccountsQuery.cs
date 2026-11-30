using MediatR;

using ProfitFox.Application.Contracts.Accounts;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Services.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts;

namespace ProfitFox.Application.Queries.Accounts;

/// <summary>
///     The accounts a token of T-Invest sees, each with whether it can be an account of the bench and why not (change
///     add-tinvest-accounts, design.md, decision 3; spec exchange-accounts «Счета токена Т-Инвест»). Nothing is kept, and the
///     token goes only to T-Invest.
/// </summary>
public sealed record GetTInvestBrokerAccountsQuery(string? Token) : IRequest<IReadOnlyList<BrokerAccountInternal>>;

/// <remarks>The reader of T-Invest is built when a token is there to ask with.</remarks>
internal sealed class GetTInvestBrokerAccountsQueryHandler(Lazy<ITInvestAccountReader> tinvest) : IRequestHandler<GetTInvestBrokerAccountsQuery, IReadOnlyList<BrokerAccountInternal>>
{
    /// <exception cref="AccountRequestException">There is no token, or it is not printable ASCII.</exception>
    /// <exception cref="ExchangeKeyRejectedException">T-Invest does not take the token.</exception>
    /// <exception cref="ExchangeUnavailableException">T-Invest did not answer.</exception>
    /// <exception cref="ExchangeException">T-Invest refused for another reason.</exception>
    public async Task<IReadOnlyList<BrokerAccountInternal>> Handle(GetTInvestBrokerAccountsQuery request, CancellationToken cancellationToken)
    {
        if (TInvestAccountRules.CheckToken(request.Token) is { } refused)
        {
            throw new AccountRequestException([refused]);
        }

        IReadOnlyList<BrokerAccountInfo> accounts = await tinvest.Value.AccountsAsync(request.Token!.Trim(), cancellationToken);
        return [.. accounts.Select(account => new BrokerAccountInternal(account, TInvestAccountRules.Check(account)))];
    }
}
