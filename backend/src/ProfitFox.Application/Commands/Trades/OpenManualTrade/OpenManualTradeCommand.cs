using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Application.Commands.Trades.OpenManualTrade;

/// <summary>
///     The entry by hand without an idea from the page of a pair (change add-manual-trades, design.md, decision 3; spec
///     manual-trades «Ручной вход со страницы пары»): the same way as the entry by an idea — every check again on data read
///     anew, and the trade written with its entry order in one transaction, the limits counted anew under the lock of the
///     entry; the trading Worker sends the order. The trade has no idea: its typed stop it keeps as the stop of an idea, for a
///     new limit to count its stop anew, its typed target and its end typed or none. It gets the leverage, the wait for the
///     entry, the attempts to put the stop back and the plan of the protection of the profit of the settings now.
/// </summary>
public sealed record OpenManualTradeCommand(string Symbol, TradeSide Side, Guid? AccountId, decimal? Amount, decimal? Stop, decimal? Target, DateTimeOffset? Until) : IRequest<Trade>;

internal sealed class OpenManualTradeCommandHandler(EntryContextReader reader, ITradeRepository trades, TimeProvider time) : IRequestHandler<OpenManualTradeCommand, Trade>
{
    /// <exception cref="TradeEntryRefusedException">A check did not pass; nothing was written.</exception>
    /// <exception cref="KeyNotFoundException">Bybit does not know the pair, or there is no account of the id.</exception>
    /// <exception cref="ExchangeUnavailableException">Bybit did not answer.</exception>
    /// <exception cref="ExchangeException">Bybit refused a read for another reason.</exception>
    public async Task<Trade> Handle(OpenManualTradeCommand request, CancellationToken cancellationToken)
    {
        var intent = EntryIntent.Manual(request.Symbol, request.Side, request.Stop, request.Target, request.Until);
        EntryContext context = await reader.ReadManualAsync(intent, request.AccountId, request.Amount, cancellationToken);
        EntryCalculation count = EntryCalculator.Count(context.Input);
        if (!count.Passed || context.Account is null || count.Stop is null || count.StopSource is null)
        {
            throw new TradeEntryRefusedException([.. count.Checks.Where(check => !check.Passed)]);
        }

        TradeSettings settings = context.Input.Settings;
        DateTimeOffset now = time.GetUtcNow();
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        Trade trade = new Trade
        {
            Id = Guid.NewGuid(),
            Symbol = intent.Symbol,
            Side = count.Side,
            // Cut to a whole second, as a moved end is (review of change add-manual-trades).
            Until = count.Until is { } end ? Trade.WholeSecond(end) : null,
            AccountId = context.Account.Id,
            AccountName = context.Account.Name,
            Amount = count.Amount,
            Leverage = count.Leverage,
            ClickPrice = count.Price,
            Quantity = count.Quantity,
            Stop = count.Stop.Value,
            StopSource = count.StopSource.Value,
            // The typed stop and the limit the stop was counted by (design.md, decision 2): a new limit counts the stop anew
            // from them, as it does the stop of an idea.
            IdeaStop = count.IdeaStop,
            LossLimit = settings.MaxLossPercent,
            Target = count.Target,
            EntryWait = settings.EntryWait,
            StopAttempts = settings.StopAttempts,
            Plan = settings.ProfitProtection && !settings.Profit.Empty ? settings.Profit : ProfitPlan.None,
            CreatedAt = now
        }.Checked();

        var entry = new TradeOrder(trade.Id, 1, TradeOrderPurpose.Entry, null, trade.Quantity, TradeOrderStatus.Pending, 0, now, null, null, now);
        if (await trades.OpenAsync(trade, entry, settings.MaxOpenTrades!.Value, settings.MaxTotalAmount!.Value, cancellationToken) is { } refusal)
        {
            throw new TradeEntryRefusedException([refusal.Check]);
        }

        return trade;
    }
}
