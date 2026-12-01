using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Commands.Trades.OpenTrade;

/// <summary>
///     The entry by an idea (change take-idea-trades, design.md, decisions 2, 4 and 7; spec idea-trades «Вход в идею по
///     клику»): every check again on data read anew, and the trade written with its entry order in one transaction, the limits
///     counted anew under the lock of the entry. The order goes to Bybit from the trading Worker, not from here: the API only
///     reads Bybit. The trade gets the leverage, the wait for the entry and the attempts to put the stop back of the settings
///     now, and keeps them; and the plan of the protection of the profit while it is switched on. The stop of the idea and the
///     limit of the loss of the click it keeps too, for a new limit to count its stop anew.
/// </summary>
public sealed record OpenTradeCommand(Guid IdeaId, Guid? AccountId, decimal? Amount) : IRequest<Trade>;

internal sealed class OpenTradeCommandHandler(EntryContextReader reader, ITradeRepository trades, TimeProvider time) : IRequestHandler<OpenTradeCommand, Trade>
{
    /// <exception cref="TradeEntryRefusedException">A check did not pass; nothing was written.</exception>
    /// <exception cref="KeyNotFoundException">There is no idea or no account of the id.</exception>
    /// <exception cref="ExchangeUnavailableException">Bybit did not answer.</exception>
    /// <exception cref="ExchangeException">Bybit refused a read for another reason.</exception>
    public async Task<Trade> Handle(OpenTradeCommand request, CancellationToken cancellationToken)
    {
        // The entry reads all anew, the dialog keeps the reads of an account of T-Invest 5 seconds (change take-moex-idea-trades,
        // design.md, decision 4).
        EntryContext context = await reader.ReadAsync(request.IdeaId, request.AccountId, request.Amount, cancellationToken, fresh: true);
        EntryCalculation count = EntryCalculator.Count(context.Input);
        if (!count.Passed || context.Account is null || count.Stop is null || count.StopSource is null)
        {
            throw new TradeEntryRefusedException([.. count.Checks.Where(check => !check.Passed)]);
        }

        TradeSettings settings = context.Input.Settings;
        DateTimeOffset now = time.GetUtcNow();
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        var trade = new Trade
        {
            Id = Guid.NewGuid(),
            IdeaId = context.Input.Idea.Id,
            Symbol = context.Input.Idea.Symbol,
            Side = count.Side,
            StrategyId = context.Input.Idea.StrategyId,
            Strategy = context.Input.Idea.StrategyName,
            Version = context.Input.Idea.StrategyVersion,
            Timeframe = context.Input.Idea.Timeframe,
            IdeaMoment = context.Input.Idea.Moment,
            IdeaUntil = context.Input.Idea.Until ?? context.Input.Idea.Moment + context.Input.Idea.After,
            Until = context.Input.Idea.Until ?? context.Input.Idea.Moment + context.Input.Idea.After,
            IdeaEntry = count.IdeaEntry,
            AccountId = context.Account.Id,
            AccountName = context.Account.Name,
            Amount = count.Amount,
            Leverage = count.Leverage,
            ClickPrice = count.Price,
            Quantity = count.Quantity,
            Stop = count.Stop.Value,
            StopSource = count.StopSource.Value,
            // The stop of the idea and the limit the stop was counted by (change apply-loss-limit-to-open-trades, design.md,
            // decision 1): a new limit counts the stop anew from them, whether the idea is still there or not.
            IdeaStop = count.IdeaStop,
            LossLimit = settings.MaxLossPercent,
            Target = count.Target,
            EntryWait = settings.EntryWait,
            StopAttempts = settings.StopAttempts,
            // The plan of the settings while the switch is on, and none while it is off (change add-profit-protection,
            // design.md, decision 2): the trade keeps it whatever the settings become.
            Plan = settings.ProfitProtection && !settings.Profit.Empty ? settings.Profit : ProfitPlan.None,
            CreatedAt = now
        };
        if (context.Terms is { } terms)
        {
            // A trade on a share (change take-moex-idea-trades, design.md, decision 2): roubles, whole lots, no leverage and no
            // plan, the end in trading time, the rate of the fee of the set for the estimates, the key of the request of its
            // entry written with it.
            trade = new Trade
            {
                Id = trade.Id,
                IdeaId = trade.IdeaId,
                Symbol = trade.Symbol,
                Exchange = Exchange.TInvest,
                InstrumentUid = terms.Uid,
                Lot = terms.Lot,
                Currency = Trade.Rub,
                FeeRate = (settings.FeePercent ?? 0m) / 100m,
                IdeaAfter = context.Input.Idea.After,
                Side = trade.Side,
                StrategyId = trade.StrategyId,
                Strategy = trade.Strategy,
                Version = trade.Version,
                Timeframe = trade.Timeframe,
                IdeaMoment = trade.IdeaMoment,
                IdeaUntil = count.Until,
                Until = count.Until,
                IdeaEntry = trade.IdeaEntry,
                AccountId = trade.AccountId,
                AccountName = trade.AccountName,
                Amount = count.Value,
                Leverage = 1,
                ClickPrice = trade.ClickPrice,
                Quantity = trade.Quantity,
                Stop = trade.Stop,
                StopSource = trade.StopSource,
                IdeaStop = trade.IdeaStop,
                LossLimit = trade.LossLimit,
                Target = trade.Target,
                EntryWait = trade.EntryWait,
                StopAttempts = trade.StopAttempts,
                Plan = ProfitPlan.None,
                CreatedAt = trade.CreatedAt
            };
        }

        var entry = new TradeOrder(trade.Id, 1, TradeOrderPurpose.Entry, null, trade.Quantity, TradeOrderStatus.Pending, 0, now, null, null, now, RequestId: trade.OnShare ? Guid.NewGuid() : null);
        if (await trades.OpenAsync(trade, entry, settings.MaxOpenTrades!.Value, settings.MaxTotalAmount!.Value, cancellationToken) is { } refusal)
        {
            throw new TradeEntryRefusedException([refusal.Check]);
        }

        return trade;
    }
}
