using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Commands.Trades.MoveTradeEnd;

/// <summary>
///     «Сохранить срок» (change add-trade-window, design.md, decision 3; spec idea-trades «Смена срока сделки»): the end of an
///     open trade on Bybit moves to <paramref name="Until" />, earlier or later than the end of its idea, not nearer than
///     <see cref="Trade.EndMargin" />. The end of an open trade on a share is its duration <paramref name="TradingAfter" /> in
///     trading time from the moment of its idea, not less than <see cref="Trade.EndMargin" /> of trading time from now (change
///     edit-share-trade-stop-and-end, design.md, decision 4). The trading Worker closes the trade by it from its next pass.
///     <paramref name="Clear" /> takes the end of an open trade by hand away, and no end closes it then (change
///     add-manual-trades, design.md, decision 4); the end of a trade by an idea stays.
/// </summary>
public sealed record MoveTradeEndCommand(Guid Id, DateTimeOffset? Until, TimeSpan? TradingAfter = null, bool Clear = false) : IRequest<Trade>;

internal sealed class MoveTradeEndCommandHandler(ITradeRepository trades, ITradingCalendarProvider calendars, TimeProvider time) : IRequestHandler<MoveTradeEndCommand, Trade>
{
    /// <exception cref="KeyNotFoundException">There is no trade of the id.</exception>
    /// <exception cref="TradeRequestException">
    ///     The end is not in the form of the exchange of the trade, or it is both given and taken away.
    /// </exception>
    /// <exception cref="TradeConflictException">
    ///     The trade is not open, the end is nearer than a minute — of trading time for a share — or past, the calendar of the
    ///     trading is not known, a trade on a share has no duration of its idea in trading time, or the end taken away is that of
    ///     a trade by an idea.
    /// </exception>
    public async Task<Trade> Handle(MoveTradeEndCommand request, CancellationToken cancellationToken)
    {
        if (request.Clear && (request.Until is not null || request.TradingAfter is not null))
        {
            throw new TradeRequestException("Срок задают или убирают: until и clear вместе не принимаются.");
        }

        Trade trade = await trades.FindAsync(request.Id, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {request.Id}.");
        if (request.Clear)
        {
            return await ClearAsync(request.Id, cancellationToken);
        }

        return trade.OnShare ? await MoveShareAsync(trade, request, cancellationToken) : await MoveAsync(request, cancellationToken);
    }

    // «Без срока» (change add-manual-trades, design.md, decision 4): only a trade by hand loses its end, under the lock of the
    // trade; a trade without an end writes nothing.
    private async Task<Trade> ClearAsync(Guid id, CancellationToken cancellationToken)
    {
        TradeState? state = null;
        bool manual = true;
        TradeBook book = await trades.ChangeAsync(id, null, changed =>
        {
            state = changed.Trade.State;
            manual = changed.Trade.Manual;
            return manual && state == TradeState.Open && changed.Trade.ClearEnd();
        }, null, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {id}.");
        if (!manual)
        {
            throw new TradeConflictException("Срок сделки по идее убрать нельзя.");
        }

        return Answer(state, true, book, "");
    }

    private async Task<Trade> MoveAsync(MoveTradeEndCommand request, CancellationToken cancellationToken)
    {
        if (request is not { Until: { } until, TradingAfter: null })
        {
            throw new TradeRequestException("Срок сделки Bybit — момент: until в миллисекундах.");
        }

        DateTimeOffset now = time.GetUtcNow();
        TradeState? state = null;
        bool taken = true;
        // One change under the lock of the trade, as «Закрыть по рынку»: the end that is already there writes nothing.
        TradeBook book = await trades.ChangeAsync(request.Id, null, changed =>
        {
            state = changed.Trade.State;
            if (state != TradeState.Open || Trade.WholeSecond(until) == changed.Trade.Until)
            {
                return false;
            }

            taken = changed.Trade.MoveEnd(until, now);
            return taken;
        }, null, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {request.Id}.");
        return Answer(state, taken, book, "Срок ближе минуты: закройте сделку кнопкой „Закрыть по рынку“.");
    }

    // The end of a trade on a share in trading time (decision 4): its end in the list is the estimate of the calendar, as at the
    // click — the moment of the idea and the duration on the wall when a day on the way is not known.
    private async Task<Trade> MoveShareAsync(Trade trade, MoveTradeEndCommand request, CancellationToken cancellationToken)
    {
        if (request is not { TradingAfter: { } after, Until: null })
        {
            throw new TradeRequestException("Срок сделки по акции — торговое время: tradingAfter в минутах.");
        }

        // A trade written without the duration of its idea in trading time has none to move (review of change
        // edit-share-trade-stop-and-end, round 1); the duration of the idea is fixed at the click, so the trade read before
        // the lock tells it.
        if (trade.IdeaAfter is null)
        {
            throw new TradeConflictException("У сделки нет срока идеи в торговом времени: срок не меняется.");
        }

        TradingCalendar calendar;
        try
        {
            calendar = await calendars.Get(Exchange.TInvest, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new TradeConflictException("Календарь торгов неизвестен: срок не меняется, попробуйте позже.");
        }

        DateTimeOffset now = time.GetUtcNow();
        TradeState? state = null;
        bool taken = true;
        TradeBook book = await trades.ChangeAsync(request.Id, null, changed =>
        {
            state = changed.Trade.State;
            if (state != TradeState.Open || after == changed.Trade.TradingDuration)
            {
                return false;
            }

            DateTimeOffset until = calendar.Add(changed.Trade.IdeaMoment!.Value, after) ?? changed.Trade.IdeaMoment.Value + after;
            taken = changed.Trade.MoveShareEnd(after, calendar.Elapsed(changed.Trade.IdeaMoment.Value, now), until);
            return taken;
        }, null, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {request.Id}.");
        return Answer(state, taken, book, "До срока меньше минуты торгового времени: закройте сделку кнопкой „Закрыть по рынку“.");
    }

    private static Trade Answer(TradeState? state, bool taken, TradeBook book, string near)
    {
        return state switch
        {
            TradeState.Open when taken => book.Trade,
            TradeState.Open => throw new TradeConflictException(near),
            TradeState.Pending => throw new TradeConflictException("Срок меняется только у открытой сделки: эта ещё ждёт входа."),
            TradeState.Closing => throw new TradeConflictException("Сделка уже закрывается."),
            TradeState.Error => throw new TradeConflictException("Сделка в „Ошибке“: срок не меняется."),
            _ => throw new TradeConflictException("Сделка уже закрыта.")
        };
    }
}
