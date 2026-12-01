using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Application.Commands.Trades.SetTradeHandStop;

/// <summary>
///     «Сохранить стоп» (change hand-stop-over-loss-limit, design.md, decisions 2 and 5; spec trade-risk «Стоп идеи сделки» and
///     «Проверка стопа идеи сделки»): the stop of this open trade only, set by hand — it stands as typed, no limit of the loss
///     cuts it or counts it anew. The trading Worker puts it on the exchange. A trade on a share is checked by the last price
///     of the share at the broker and the step of its price, and the guard of its stop-loss moves it at the broker (change
///     edit-share-trade-stop-and-end, design.md, decisions 1 and 2).
/// </summary>
public sealed record SetTradeHandStopCommand(Guid Id, decimal Stop) : IRequest<Trade>;

internal sealed class SetTradeHandStopCommandHandler(ITradeRepository trades, ITradeQuotes quotes) : IRequestHandler<SetTradeHandStopCommand, Trade>
{
    /// <exception cref="KeyNotFoundException">There is no trade of the id.</exception>
    /// <exception cref="TradeConflictException">
    ///     The trade is not open, the price of the pair is not known, the stop is not on the side of the loss from it, or the
    ///     stop is half the way to the liquidation at the leverage of the trade or farther — at any limit of the loss.
    /// </exception>
    public async Task<Trade> Handle(SetTradeHandStopCommand request, CancellationToken cancellationToken)
    {
        Trade trade = await trades.FindAsync(request.Id, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {request.Id}.");
        TradeStops.RefuseNotOpen(trade.State);
        (decimal price, decimal tick) = await TradeStops.QuoteAsync(quotes, trade, cancellationToken);
        // The stop is checked as it is stored, on the step of the price (review of change edit-share-trade-stop-and-end, round
        // 1): the typed 68.03 below the price 68.04 is 68.05 on the step 0.05, above it.
        decimal stop = ProtectiveStop.ToStep(request.Stop, tick, MidpointRounding.AwayFromZero);
        int sign = (int)trade.Side;
        if ((price - stop) * sign <= 0)
        {
            throw new TradeConflictException(trade.Side == TradeSide.Long
                ? $"Стоп лонга должен быть ниже цены {TradeTexts.Price(price)}."
                : $"Стоп шорта должен быть выше цены {TradeTexts.Price(price)}.");
        }

        // Decision 5: the guard of the liquidation stands at any limit — before, the limit capped the stop instead.
        if ((trade.ClickPrice - stop) * sign / trade.ClickPrice * 100m >= 100m / (2 * trade.Leverage))
        {
            throw new TradeConflictException("Стоп должен быть ближе половины пути до ликвидации.");
        }

        TradeState? state = null;
        // One change under the lock of the trade, as «Сохранить срок»: the same stop set by hand writes nothing.
        TradeBook book = await trades.ChangeAsync(request.Id, null, changed =>
        {
            state = changed.Trade.State;
            return state == TradeState.Open && changed.Trade.SetHandStop(stop, tick);
        }, null, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {request.Id}.");
        TradeStops.RefuseNotOpen(state ?? book.Trade.State);
        return book.Trade;
    }
}

/// <summary>
///     What «Сохранить стоп» and «Вернуть к риску» share (change hand-stop-over-loss-limit, design.md, decisions 4 and 5): the
///     refusal of a trade not open, and the price and the step of the price of its pair read from the exchange.
/// </summary>
internal static class TradeStops
{
    /// <summary>
    ///     Refuses a change of a trade on a share with <paramref name="reason" />: its plan is not changed (change
    ///     take-moex-idea-trades, design.md, decision 20; change edit-share-trade-stop-and-end, design.md, decision 1).
    /// </summary>
    /// <exception cref="TradeConflictException">The trade is on a share.</exception>
    public static void RefuseShare(Trade trade, string reason)
    {
        if (trade.OnShare)
        {
            throw new TradeConflictException(reason);
        }
    }

    /// <exception cref="TradeConflictException">The trade is not open.</exception>
    public static void RefuseNotOpen(TradeState state)
    {
        if (state == TradeState.Open)
        {
            return;
        }

        throw new TradeConflictException(state switch
        {
            TradeState.Pending => "Стоп меняется только у открытой сделки: эта ещё ждёт входа.",
            TradeState.Closing => "Сделка уже закрывается.",
            TradeState.Error => "Сделка в „Ошибке“: стоп не меняется.",
            _ => "Сделка уже закрыта."
        });
    }

    /// <summary>
    ///     The last price and the step of the price of the pair of the trade (change edit-share-trade-stop-and-end, design.md,
    ///     decision 1). A pair of Bybit without its rules takes the stop without the step; a share is never taken without its
    ///     step, since the broker refuses a price off it.
    /// </summary>
    /// <exception cref="TradeConflictException">The price, or the step of a share, is not known.</exception>
    public static async Task<(decimal Price, decimal Tick)> QuoteAsync(ITradeQuotes quotes, Trade trade, CancellationToken cancellationToken)
    {
        decimal price = await quotes.PriceAsync(trade, cancellationToken)
                        ?? throw new TradeConflictException(trade.OnShare ? "Цена акции у брокера неизвестна." : "Цена пары неизвестна.");
        decimal tick = await quotes.TickAsync(trade, cancellationToken) ?? throw new TradeConflictException("Шаг цены акции неизвестен.");
        return (price, tick);
    }
}
