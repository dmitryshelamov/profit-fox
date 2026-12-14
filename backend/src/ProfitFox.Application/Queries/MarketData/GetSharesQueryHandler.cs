using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Queries.MarketData;

internal sealed class GetSharesQueryHandler(IInstrumentCatalog catalog, TInvestSettings? tinvest = null, ShareCosts? costs = null) : IRequestHandler<GetSharesQuery, SharesInternal>
{
    /// <exception cref="HistoryUnavailableException">The catalog did not answer.</exception>
    public async Task<SharesInternal> Handle(GetSharesQuery request, CancellationToken cancellationToken)
    {
        bool enabled = tinvest is { Enabled: true };
        return new SharesInternal(enabled, costs ?? ShareCosts.Default, enabled ? await catalog.Shares(cancellationToken) : []);
    }
}
