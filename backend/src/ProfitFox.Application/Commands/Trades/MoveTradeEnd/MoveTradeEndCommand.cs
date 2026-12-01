using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;

namespace ProfitFox.Application.Commands.Trades.MoveTradeEnd;

/// <summary>
///     «Сохранить срок» (change add-trade-window, design.md, decision 3; spec idea-trades «Смена срока сделки»): the end of an
///     open trade moves to <paramref name="Until" />, earlier or later than the end of its idea, not nearer than
///     <see cref="Trade.EndMargin" />. The trading Worker closes the trade by it from its next pass.
/// </summary>
public sealed record MoveTradeEndCommand(Guid Id, DateTimeOffset Until) : IRequest<Trade>;

internal sealed class MoveTradeEndCommandHandler(ITradeRepository trades, TimeProvider time) : IRequestHandler<MoveTradeEndCommand, Trade>
{
    /// <exception cref="KeyNotFoundException">There is no trade of the id.</exception>
    /// <exception cref="TradeConflictException">The trade is not open, or the end is nearer than a minute or past.</exception>
    public async Task<Trade> Handle(MoveTradeEndCommand request, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        TradeState? state = null;
        // The end of a trade on a share comes in trading time and does not move (change take-moex-idea-trades, design.md,
        // decision 20).
        if (await trades.FindAsync(request.Id, cancellationToken) is { OnShare: true } share)
        {
            SetTradeHandStop.TradeStops.RefuseShare(share, "У сделки по акции срок не меняется: он идёт в торговом времени.");
        }

        bool taken = true;
        // One change under the lock of the trade, as «Закрыть по рынку»: the end that is already there writes nothing.
        TradeBook book = await trades.ChangeAsync(request.Id, null, changed =>
        {
            state = changed.Trade.State;
            if (state != TradeState.Open || Trade.WholeSecond(request.Until) == changed.Trade.Until)
            {
                return false;
            }

            taken = changed.Trade.MoveEnd(request.Until, now);
            return taken;
        }, null, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {request.Id}.");
        return state switch
        {
            TradeState.Open when taken => book.Trade,
            TradeState.Open => throw new TradeConflictException("Срок ближе минуты: закройте сделку кнопкой „Закрыть по рынку“."),
            TradeState.Pending => throw new TradeConflictException("Срок меняется только у открытой сделки: эта ещё ждёт входа."),
            TradeState.Closing => throw new TradeConflictException("Сделка уже закрывается."),
            TradeState.Error => throw new TradeConflictException("Сделка в „Ошибке“: срок не меняется."),
            _ => throw new TradeConflictException("Сделка уже закрыта.")
        };
    }
}
