using MediatR;

using ProfitFox.Application.Commands.Trades.SetTradeHandStop;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;

namespace ProfitFox.Application.Commands.Trades.DropTradeHandStop;

/// <summary>
///     «Вернуть к риску» (change hand-stop-over-loss-limit, design.md, decision 4; spec trade-risk «Вернуть стоп к риску»): the
///     stop set by hand of this open trade goes back to the rule of the entry — the nearer of the stop of the idea at the click
///     and the limit of the loss of the settings now —, and a new limit counts it anew again. The trading Worker puts it on the
///     exchange — the guard of the stop-loss of a trade on a share moves it at the broker.
/// </summary>
public sealed record DropTradeHandStopCommand(Guid Id) : IRequest<Trade>;

internal sealed class DropTradeHandStopCommandHandler(ITradeRepository trades, ITradeSettingsRepository settings, ITradeQuotes quotes)
    : IRequestHandler<DropTradeHandStopCommand, Trade>
{
    /// <exception cref="KeyNotFoundException">There is no trade of the id.</exception>
    /// <exception cref="TradeConflictException">
    ///     The trade is not open, its stop is not set by hand, the price of the pair is not known, there is neither a limit nor
    ///     a stop of the idea, or the new stop is not on the side of the loss from the price: nothing changes.
    /// </exception>
    public async Task<Trade> Handle(DropTradeHandStopCommand request, CancellationToken cancellationToken)
    {
        Trade trade = await trades.FindAsync(request.Id, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {request.Id}.");
        Refuse(trade.State, trade.StopSource);
        (decimal price, decimal tick) = await TradeStops.QuoteAsync(quotes, trade, cancellationToken);
        // The limit of the set of risk of the exchange of the trade, as at the entry (change edit-share-trade-stop-and-end,
        // design.md, decision 1).
        decimal? percent = (await settings.GetAsync(trade.Exchange, cancellationToken)).MaxLossPercent;

        (TradeState State, StopSource Source)? seen = null;
        string? refusal = null;
        // Under the lock of the trade: the new stop the price has passed is refused before it is written, so the button does
        // not close the trade by the market (decision 4).
        TradeBook book = await trades.ChangeAsync(request.Id, null, changed =>
        {
            seen = (changed.Trade.State, changed.Trade.StopSource);
            if (changed.Trade.State != TradeState.Open || changed.Trade.StopSource != StopSource.Hand)
            {
                return false;
            }

            if (percent is null && changed.Trade.IdeaStop is null)
            {
                // A trade by hand keeps its typed stop as the stop of an idea (change add-manual-trades, design.md, decision 2).
                refusal = changed.Trade.Manual
                    ? "Предел потери не задан, а стопа при входе нет: стоп вернуть не к чему."
                    : "Предел потери не задан, а у идеи нет стопа: стоп вернуть не к чему.";
                return false;
            }

            changed.Trade.DropHandStop(percent, tick);
            if ((price - changed.Trade.Stop) * (int)changed.Trade.Side <= 0)
            {
                refusal = $"Стоп по «Риску» {TradeTexts.Price(changed.Trade.Stop)} уже за ценой {TradeTexts.Price(price)}.";
                return false;
            }

            return true;
        }, null, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {request.Id}.");
        if (refusal is not null)
        {
            throw new TradeConflictException(refusal);
        }

        (TradeState state, StopSource source) = seen ?? (book.Trade.State, book.Trade.StopSource);
        Refuse(state, source);
        return book.Trade;
    }

    private static void Refuse(TradeState state, StopSource source)
    {
        TradeStops.RefuseNotOpen(state);
        if (source != StopSource.Hand)
        {
            throw new TradeConflictException("У сделки нет стопа руками.");
        }
    }
}
