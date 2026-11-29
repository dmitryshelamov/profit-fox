using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Application.Commands.Trades.ChangeTradeIdeaStop;

/// <summary>
///     «Сохранить стоп» (change edit-trade-stop-and-plan, design.md, decision 4; spec trade-risk «Стоп идеи сделки» and «Проверка
///     стопа идеи сделки»): the stop of the idea of this open trade only. Its stop is counted anew by the rule of the entry with
///     the limit of the loss of the settings now; the trading Worker puts it on the exchange.
/// </summary>
public sealed record ChangeTradeIdeaStopCommand(Guid Id, decimal IdeaStop) : IRequest<TradeIdeaStopChange>;

/// <summary>
///     The trade after the change, and whether its stop stands at the limit rather than at the price the owner typed.
/// </summary>
public sealed record TradeIdeaStopChange(Trade Trade, bool AtLimit);

internal sealed class ChangeTradeIdeaStopCommandHandler(ITradeRepository trades, ITradeSettingsRepository settings, IExchangeMarket market)
    : IRequestHandler<ChangeTradeIdeaStopCommand, TradeIdeaStopChange>
{
    /// <exception cref="KeyNotFoundException">There is no trade of the id.</exception>
    /// <exception cref="TradeConflictException">
    ///     The trade is not open, the price of the pair is not known, the stop is not on the side of the loss from it, or —
    ///     without a limit of the loss — the stop is half the way to the liquidation or farther.
    /// </exception>
    public async Task<TradeIdeaStopChange> Handle(ChangeTradeIdeaStopCommand request, CancellationToken cancellationToken)
    {
        Trade trade = await trades.FindAsync(request.Id, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {request.Id}.");
        Refuse(trade.State);
        TradeSettings risk = await settings.GetAsync(cancellationToken);
        decimal price = await PriceAsync(trade.Symbol, cancellationToken) ?? throw new TradeConflictException("Цена пары неизвестна.");
        decimal tick = await TickAsync(trade.Symbol, cancellationToken);
        int sign = (int)trade.Side;
        if ((price - request.IdeaStop) * sign <= 0)
        {
            throw new TradeConflictException(trade.Side == TradeSide.Long
                ? $"Стоп лонга должен быть ниже цены {TradeTexts.Price(price)}."
                : $"Стоп шорта должен быть выше цены {TradeTexts.Price(price)}.");
        }

        if (risk.MaxLossPercent is null && (trade.ClickPrice - request.IdeaStop) * sign / trade.ClickPrice * 100m >= 100m / (2 * trade.Leverage))
        {
            throw new TradeConflictException("Стоп должен быть ближе половины пути до ликвидации.");
        }

        TradeState? state = null;
        // One change under the lock of the trade, as «Сохранить срок»: the same stop of the idea writes nothing.
        TradeBook book = await trades.ChangeAsync(request.Id, null, changed =>
        {
            state = changed.Trade.State;
            return state == TradeState.Open && changed.Trade.ChangeIdeaStop(request.IdeaStop, risk.MaxLossPercent, tick);
        }, null, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {request.Id}.");
        Refuse(state ?? book.Trade.State);
        return new TradeIdeaStopChange(book.Trade, book.Trade.StopSource == StopSource.Limit);
    }

    private static void Refuse(TradeState state)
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

    // The step of the price of the pair; without the rules the stop is taken without the step.
    private async Task<decimal> TickAsync(string symbol, CancellationToken cancellationToken)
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

    private async Task<decimal?> PriceAsync(string symbol, CancellationToken cancellationToken)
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
