using MediatR;

using ProfitFox.Application.Contracts.Trades;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Application.Queries.Trades;

/// <summary>
///     The count of an entry by hand for its window (change add-manual-trades, design.md, decision 3; spec manual-trades
///     «Расчёт ручного входа»): the numbers of the entry by an idea but those of the idea, with the stop, the target and the end
///     typed, and every check, given whole whether the checks pass or not. An empty account or amount is taken from the
///     settings. Nothing is written but the margin mode of the account Bybit named.
/// </summary>
public sealed record PreviewManualEntryQuery(string Symbol, TradeSide Side, Guid? AccountId, decimal? Amount, decimal? Stop, decimal? Target, DateTimeOffset? Until)
    : IRequest<EntryPreviewInternal>;

internal sealed class PreviewManualEntryQueryHandler(EntryContextReader reader) : IRequestHandler<PreviewManualEntryQuery, EntryPreviewInternal>
{
    /// <exception cref="KeyNotFoundException">Bybit does not know the pair, or there is no account of the id.</exception>
    /// <exception cref="ExchangeUnavailableException">Bybit did not answer.</exception>
    /// <exception cref="ExchangeException">Bybit refused a read for another reason.</exception>
    public async Task<EntryPreviewInternal> Handle(PreviewManualEntryQuery request, CancellationToken cancellationToken)
    {
        var intent = EntryIntent.Manual(request.Symbol, request.Side, request.Stop, request.Target, request.Until);
        EntryContext context = await reader.ReadManualAsync(intent, request.AccountId, request.Amount, cancellationToken);
        EntryCalculation calculation = EntryCalculator.Count(context.Input);
        return new EntryPreviewInternal(calculation, context.Account?.Id, context.Account?.Name, context.Input.Account?.Free);
    }
}
