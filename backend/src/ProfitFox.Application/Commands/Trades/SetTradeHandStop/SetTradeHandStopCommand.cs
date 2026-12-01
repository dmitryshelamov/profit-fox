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
///     cuts it or counts it anew. The trading Worker puts it on the exchange.
/// </summary>
public sealed record SetTradeHandStopCommand(Guid Id, decimal Stop) : IRequest<Trade>;

internal sealed class SetTradeHandStopCommandHandler(ITradeRepository trades, IExchangeMarket market) : IRequestHandler<SetTradeHandStopCommand, Trade>
{
    /// <exception cref="KeyNotFoundException">There is no trade of the id.</exception>
    /// <exception cref="TradeConflictException">
    ///     The trade is not open, the price of the pair is not known, the stop is not on the side of the loss from it, or the
    ///     stop is half the way to the liquidation at the leverage of the trade or farther — at any limit of the loss.
    /// </exception>
    public async Task<Trade> Handle(SetTradeHandStopCommand request, CancellationToken cancellationToken)
    {
        Trade trade = await trades.FindAsync(request.Id, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {request.Id}.");
        // The stop of a trade on a share is a stop order of the broker (change take-moex-idea-trades, design.md, decision 20).
        TradeStops.RefuseShare(trade, "У сделки по акции стоп руками не ставится: стоп-заявка стоит у брокера.");
        TradeStops.RefuseNotOpen(trade.State);
        decimal price = await TradeStops.PriceAsync(market, trade.Symbol, cancellationToken) ?? throw new TradeConflictException("Цена пары неизвестна.");
        decimal tick = await TradeStops.TickAsync(market, trade.Symbol, cancellationToken);
        int sign = (int)trade.Side;
        if ((price - request.Stop) * sign <= 0)
        {
            throw new TradeConflictException(trade.Side == TradeSide.Long
                ? $"Стоп лонга должен быть ниже цены {TradeTexts.Price(price)}."
                : $"Стоп шорта должен быть выше цены {TradeTexts.Price(price)}.");
        }

        // Decision 5: the guard of the liquidation stands at any limit — before, the limit capped the stop instead.
        if ((trade.ClickPrice - request.Stop) * sign / trade.ClickPrice * 100m >= 100m / (2 * trade.Leverage))
        {
            throw new TradeConflictException("Стоп должен быть ближе половины пути до ликвидации.");
        }

        TradeState? state = null;
        // One change under the lock of the trade, as «Сохранить срок»: the same stop set by hand writes nothing.
        TradeBook book = await trades.ChangeAsync(request.Id, null, changed =>
        {
            state = changed.Trade.State;
            return state == TradeState.Open && changed.Trade.SetHandStop(request.Stop, tick);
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
    ///     Refuses a change of a trade on a share with <paramref name="reason" />: its end, its stop and its plan are not
    ///     changed (change take-moex-idea-trades, design.md, decision 20).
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
    ///     The step of the price of the pair; without the rules the stop is taken without the step.
    /// </summary>
    public static async Task<decimal> TickAsync(IExchangeMarket market, string symbol, CancellationToken cancellationToken)
    {
        try
        {
            return (await market.RulesAsync(symbol, cancellationToken))?.TickSize ?? 0m;
        }
        catch (ExchangeUnavailableException)
        {
            return 0m;
        }
    }

    /// <summary>
    ///     The last price of the pair; null when the exchange does not give it.
    /// </summary>
    public static async Task<decimal?> PriceAsync(IExchangeMarket market, string symbol, CancellationToken cancellationToken)
    {
        try
        {
            return await market.PriceAsync(symbol, cancellationToken) is { } price and > 0 ? price : null;
        }
        catch (ExchangeUnavailableException)
        {
            return null;
        }
    }
}
