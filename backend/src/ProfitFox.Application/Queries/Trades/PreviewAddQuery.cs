using MediatR;

using ProfitFox.Application.Contracts.Trades;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Services.Trades;

namespace ProfitFox.Application.Queries.Trades;

/// <summary>
///     The count of an add of <see cref="Amount" /> to the position of a trade (change add-to-trade, design.md, decision 2; spec
///     idea-trades «Расчёт добавки»): given whole whether the checks pass or not. Nothing is written but the margin mode of the
///     account Bybit named.
/// </summary>
public sealed record PreviewAddQuery(Guid TradeId, decimal Amount) : IRequest<AddPreviewInternal>;

internal sealed class PreviewAddQueryHandler(EntryContextReader reader) : IRequestHandler<PreviewAddQuery, AddPreviewInternal>
{
    /// <exception cref="KeyNotFoundException">There is no trade of the id.</exception>
    /// <exception cref="ExchangeUnavailableException">Bybit did not answer.</exception>
    /// <exception cref="ExchangeException">Bybit refused a read for another reason.</exception>
    public async Task<AddPreviewInternal> Handle(PreviewAddQuery request, CancellationToken cancellationToken)
    {
        AddContext context = await reader.ReadAddAsync(request.TradeId, request.Amount, cancellationToken);
        return new AddPreviewInternal(EntryCalculator.CountAdd(context.Input), context.Input.Account?.Free);
    }
}
