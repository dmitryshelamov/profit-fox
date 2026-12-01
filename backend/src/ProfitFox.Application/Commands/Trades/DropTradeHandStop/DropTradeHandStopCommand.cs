using MediatR;

using ProfitFox.Application.Commands.Trades.SetTradeHandStop;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;

using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Commands.Trades.DropTradeHandStop;

/// <summary>
///     «Вернуть к риску» (change hand-stop-over-loss-limit, design.md, decision 4; spec trade-risk «Вернуть стоп к риску»): the
///     stop set by hand of this open trade goes back to the rule of the entry — the nearer of the stop of the idea at the click
///     and the limit of the loss of the settings now —, and a new limit counts it anew again. The trading Worker puts it on the
///     exchange.
/// </summary>
public sealed record DropTradeHandStopCommand(Guid Id) : IRequest<Trade>;

internal sealed class DropTradeHandStopCommandHandler(ITradeRepository trades, ITradeSettingsRepository settings, IExchangeMarket market)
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
        TradeStops.RefuseShare(trade, "У сделки по акции стопа руками нет: её стоп у брокера не меняется.");
        Refuse(trade.State, trade.StopSource);
        decimal price = await TradeStops.PriceAsync(market, trade.Symbol, cancellationToken) ?? throw new TradeConflictException("Цена пары неизвестна.");
        decimal tick = await TradeStops.TickAsync(market, trade.Symbol, cancellationToken);
        decimal? percent = (await settings.GetAsync(Exchange.Bybit, cancellationToken)).MaxLossPercent;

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
                refusal = "Предел потери не задан, а у идеи нет стопа: стоп вернуть не к чему.";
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
