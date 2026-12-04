using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Commands.Trades.AddToTrade;

/// <summary>
///     «Добавить по рынку» (change add-to-trade, design.md, decision 2; spec idea-trades «Добавка к сделке», «Проверки
///     добавки»): every check of the count again on data read anew, then one write under the lock of the entry and of the
///     trade — the emergency stop and the limit of the amount in all trades counted anew, the trade open with no add waiting,
///     the limit of the amount of the trade — of the add order waiting to be sent, with its sum and the price of the click, and
///     the amount of the trade with it. The trading Worker sends it; the command does not call the exchange to trade.
/// </summary>
public sealed record AddToTradeCommand(Guid TradeId, decimal Amount) : IRequest<Trade>;

internal sealed class AddToTradeCommandHandler(EntryContextReader reader, ITradeRepository trades, TimeProvider time) : IRequestHandler<AddToTradeCommand, Trade>
{
    /// <exception cref="TradeEntryRefusedException">A check did not pass; nothing was written.</exception>
    /// <exception cref="KeyNotFoundException">There is no trade of the id.</exception>
    /// <exception cref="ExchangeUnavailableException">Bybit did not answer.</exception>
    /// <exception cref="ExchangeException">Bybit refused a read for another reason.</exception>
    public async Task<Trade> Handle(AddToTradeCommand request, CancellationToken cancellationToken)
    {
        AddContext context = await reader.ReadAddAsync(request.TradeId, request.Amount, cancellationToken);
        AddCalculation count = EntryCalculator.CountAdd(context.Input);
        TradeSettings settings = context.Input.Settings;
        if (!count.Passed || settings.MaxAmount is not { } maxAmount || settings.MaxTotalAmount is not { } maxTotal)
        {
            throw new TradeEntryRefusedException([.. count.Checks.Where(check => !check.Passed)]);
        }

        DateTimeOffset now = time.GetUtcNow();
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        (TradeBook? book, EntryRefusal? refusal) = await trades.AddAsync(request.TradeId, request.Amount, maxTotal, changed =>
        {
            Trade trade = changed.Trade;
            if (trade.State != TradeState.Open)
            {
                return new EntryRefusal(new EntryCheck("open", false, "Добавка — только к открытой сделке"));
            }

            if (changed.Orders.FirstOrDefault(order => order.Number == 1) is { Status: not TradeOrderStatus.Filled })
            {
                return new EntryRefusal(new EntryCheck("open", false, "Вход сделки ещё не исполнился целиком"));
            }

            if (changed.Orders.Any(order => order.AddWaiting))
            {
                return new EntryRefusal(new EntryCheck("open", false, "Прошлая добавка ещё не исполнилась"));
            }

            decimal after = trade.TotalAmount + request.Amount;
            if (after > maxAmount)
            {
                return new EntryRefusal(new EntryCheck("amount", false, $"Сделка стала бы {TradeTexts.Money(after)} USDT при пределе {TradeTexts.Money(maxAmount)}; добавить можно до {TradeTexts.Money(Math.Max(0m, maxAmount - trade.TotalAmount))} USDT"));
            }

            trade.AddOrdered(request.Amount);
            changed.Put(new TradeOrder(trade.Id, changed.NextNumber, TradeOrderPurpose.Add, null, count.Quantity, TradeOrderStatus.Pending, 0, now, null, null, now, Amount: request.Amount, ClickPrice: count.Price, AddSettled: false));
            return null;
        }, cancellationToken);
        if (book is null)
        {
            throw new KeyNotFoundException($"There is no trade {request.TradeId}.");
        }

        if (refusal is not null)
        {
            throw new TradeEntryRefusedException([refusal.Check]);
        }

        return book.Trade;
    }
}
