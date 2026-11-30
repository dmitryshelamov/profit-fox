using MediatR;

using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Accounts;

/// <summary>
///     The accounts of the exchanges in the order they were added (spec exchange-accounts «Список аккаунтов»), without their
///     secrets; with <see cref="Exchange" /> only those of that exchange (change add-tinvest-accounts, design.md, decision 4).
/// </summary>
public sealed record GetAccountsQuery(Exchange? Exchange = null) : IRequest<IReadOnlyList<ExchangeAccount>>;

internal sealed class GetAccountsQueryHandler(IExchangeAccountRepository accounts) : IRequestHandler<GetAccountsQuery, IReadOnlyList<ExchangeAccount>>
{
    public async Task<IReadOnlyList<ExchangeAccount>> Handle(GetAccountsQuery request, CancellationToken cancellationToken)
    {
        IReadOnlyList<ExchangeAccount> all = await accounts.AllAsync(cancellationToken);
        return request.Exchange is { } exchange ? [.. all.Where(account => account.Exchange == exchange)] : all;
    }
}
