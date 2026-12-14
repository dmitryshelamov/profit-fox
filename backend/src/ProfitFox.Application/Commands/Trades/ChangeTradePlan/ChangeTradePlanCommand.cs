using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Commands.Trades.ChangeTradePlan;

/// <summary>
///     «Сохранить план» (change edit-trade-stop-and-plan, design.md, decision 6; spec trade-profit-protection «Смена рубежей
///     сделки», «Смена трейлинга сделки»): the levels to stand — without the filled ones — and the trailing stop of this open
///     trade only. The prices count from the mean price of its entry and the quantity that entered; the trading Worker
///     cancels the orders taken away, then places the new ones and sends the trailing stop. The settings of the risk stay.
/// </summary>
public sealed record ChangeTradePlanCommand(Guid Id, IReadOnlyList<ProfitLevel> Levels, decimal? TrailingTrigger, decimal? TrailingDistance) : IRequest<Trade>;

internal sealed class ChangeTradePlanCommandHandler(ITradeRepository trades, IExchangeMarket market, TimeProvider time) : IRequestHandler<ChangeTradePlanCommand, Trade>
{
    /// <exception cref="KeyNotFoundException">There is no trade of the id.</exception>
    /// <exception cref="TradeConflictException">The trade is not open, or the entry, the rules or the price of the pair are not known.</exception>
    /// <exception cref="TradeSettingsRequestException">The plan is refused, each problem at its row or field.</exception>
    public async Task<Trade> Handle(ChangeTradePlanCommand request, CancellationToken cancellationToken)
    {
        Trade trade = await trades.FindAsync(request.Id, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {request.Id}.");
        // A trade on a share has no plan (change take-moex-idea-trades, design.md, decisions 10 and 20).
        SetTradeHandStop.TradeStops.RefuseShare(trade, "У сделки по акции плана фиксации прибыли нет.");
        Refuse(trade.State);
        decimal entry = trade.Numbers.EntryPrice ?? throw new TradeConflictException("Цена входа сделки ещё не известна.");
        PairRules rules = await Read(() => market.RulesAsync(trade.Symbol, cancellationToken)) ?? throw new TradeConflictException("Правила пары неизвестны.");
        decimal last = await Read(() => market.PriceAsync(trade.Symbol, cancellationToken)) is { } price and > 0 ? price : throw new TradeConflictException("Цена пары неизвестна.");
        TradeFill[] entries = [.. (await trades.FillsAsync(trade.Id, cancellationToken)).Where(fill => fill.Kind == FillKind.Entry)];
        decimal fee = ProfitPlanPrices.EntryFee(entries.Sum(fill => fill.Fee), entries.Sum(fill => fill.Quantity * fill.Price));
        DateTimeOffset now = time.GetUtcNow();

        TradeState? state = null;
        IReadOnlyList<SettingsProblem> problems = [];
        // One change under the lock of the trade: the orders read there are the ones the change is counted from.
        TradeBook book = await trades.ChangeAsync(request.Id, null, changed =>
        {
            state = changed.Trade.State;
            if (state != TradeState.Open)
            {
                return false;
            }

            ProfitPlan plan = TradePlanChange.Plan(changed, request.Levels, request.TrailingTrigger, request.TrailingDistance);
            ProfitPlanPricing prices = ProfitPlanPrices.Of(plan, changed.Trade.Side, entry, fee, changed.Trade.Target, changed.Trade.Numbers.Entered, rules);
            problems = TradePlanChange.Check(changed, request.Levels, request.TrailingTrigger, request.TrailingDistance, prices, last);
            if (problems.Count > 0)
            {
                return false;
            }

            TradePlanChange.Apply(changed, request.Levels, request.TrailingTrigger, request.TrailingDistance, prices, now);
            return true;
        }, null, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {request.Id}.");
        Refuse(state ?? book.Trade.State);
        if (problems.Count > 0)
        {
            throw new TradeSettingsRequestException(problems);
        }

        return book.Trade;
    }

    private static void Refuse(TradeState state)
    {
        if (state == TradeState.Open)
        {
            return;
        }

        throw new TradeConflictException(state switch
        {
            TradeState.Pending => "План меняется только у открытой сделки: эта ещё ждёт входа.",
            TradeState.Closing => "Сделка уже закрывается.",
            TradeState.Error => "Сделка в „Ошибке“: план не меняется.",
            _ => "Сделка уже закрыта."
        });
    }

    private static async Task<T?> Read<T>(Func<Task<T?>> read)
    {
        try
        {
            return await read();
        }
        catch (ExchangeUnavailableException)
        {
            return default;
        }
    }
}
