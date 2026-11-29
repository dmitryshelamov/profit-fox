using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Domain.Entities.Trades;

/// <summary>
///     A trade by an idea with real money (change take-idea-trades, design.md, decisions 10 and 12; spec idea-trades): the
///     idea it was entered by — kept as a snapshot, since closed ideas may be removed —, the account by its id and name, the
///     amount and the leverage, the price of the click, the quantity of the entry order, its stop with where it comes from,
///     its target and its end, and the wait for the entry and the attempts to put the stop back it got at the click. Then
///     where it is, and its numbers from its fills. A move its table of states does not have throws. The plan of the
///     protection of the profit (change add-profit-protection, design.md, decisions 2, 4 and 6) it got at the click — none
///     for a trade led without it —, the stop of the breakeven once moved and when the exchange took it, and its trailing stop.
///     The end of its idea it keeps beside its own end, which the owner may move while it is open (change add-trade-window,
///     design.md, decision 1). The stop of its idea at the click and the limit of the loss its stop was counted by it keeps, so
///     a new limit counts its stop anew (change apply-loss-limit-to-open-trades, design.md, decisions 1 and 2).
/// </summary>
public sealed class Trade
{
    private static readonly Dictionary<TradeState, TradeState[]> Moves = new Dictionary<TradeState, TradeState[]>
    {
        [TradeState.Pending] = [TradeState.Open, TradeState.Cancelled, TradeState.Error, TradeState.Closed],
        [TradeState.Open] = [TradeState.Closing, TradeState.Closed, TradeState.Error],
        [TradeState.Closing] = [TradeState.Open, TradeState.Closed, TradeState.Error],
        [TradeState.Error] = [TradeState.Closed],
        [TradeState.Closed] = [],
        [TradeState.Cancelled] = []
    };

    /// <summary>
    ///     How near the moment a moved end may be: an end the Worker may already have passed is not taken.
    /// </summary>
    public static readonly TimeSpan EndMargin = TimeSpan.FromMinutes(1);

    private DateTimeOffset _until;
    private decimal _stop;
    private StopSource _stopSource;
    private decimal? _lossLimit;

    public required Guid Id { get; init; }

    public required Guid IdeaId { get; init; }

    public required string Symbol { get; init; }

    public required TradeSide Side { get; init; }

    public required Guid StrategyId { get; init; }

    public required string Strategy { get; init; }

    public required int Version { get; init; }

    public required TimeSpan Timeframe { get; init; }

    /// <summary>
    ///     The moment of the idea and its end at the click, kept once the end of the trade was moved.
    /// </summary>
    public required DateTimeOffset IdeaMoment { get; init; }

    public required DateTimeOffset IdeaUntil { get; init; }

    /// <summary>
    ///     The end of the trade: the end of its idea at the click, until <see cref="MoveEnd" /> moves it.
    /// </summary>
    public required DateTimeOffset Until
    {
        get => _until;
        init => _until = value;
    }

    /// <summary>
    ///     The entry the idea showed at the click.
    /// </summary>
    public required decimal IdeaEntry { get; init; }

    /// <summary>
    ///     Null once the account was removed; its name stays.
    /// </summary>
    public Guid? AccountId { get; init; }

    public required string AccountName { get; init; }

    public required decimal Amount { get; init; }

    public required int Leverage { get; init; }

    public required decimal ClickPrice { get; init; }

    /// <summary>
    ///     The quantity of the entry order.
    /// </summary>
    public required decimal Quantity { get; init; }

    /// <summary>
    ///     The stop of the loss and where it comes from: counted at the click, and anew only by <see cref="Recount" />.
    /// </summary>
    public required decimal Stop
    {
        get => _stop;
        init => _stop = value;
    }

    public required StopSource StopSource
    {
        get => _stopSource;
        init => _stopSource = value;
    }

    /// <summary>
    ///     The stop of the idea at the click as <see cref="EntryCalculator.Levels" /> gave it, before the step of the price;
    ///     null when the idea had none or it is not known (change apply-loss-limit-to-open-trades, design.md, decision 1).
    /// </summary>
    public decimal? IdeaStop { get; init; }

    /// <summary>
    ///     The limit of the loss of a trade, in percent, <see cref="Stop" /> was counted by; null when not known.
    /// </summary>
    public decimal? LossLimit
    {
        get => _lossLimit;
        init => _lossLimit = value;
    }

    /// <summary>
    ///     <see cref="Stop" /> was counted anew and is not on the exchange yet (design.md, decision 4).
    /// </summary>
    public bool StopMoved { get; set; }

    public decimal? Target { get; init; }

    public required TimeSpan EntryWait { get; init; }

    public required int StopAttempts { get; init; }

    public int StopFailures { get; set; }

    /// <summary>
    ///     The plan of the protection of the profit the trade got at the click and keeps: <see cref="ProfitPlan.None" /> for a
    ///     trade led without it (design.md, decision 2).
    /// </summary>
    public ProfitPlan Plan { get; init; } = ProfitPlan.None;

    /// <summary>
    ///     The stop moved to the breakeven: written before it is sent, back to null when the exchange refused it while not yet
    ///     taken (design.md, decision 4). <see cref="Stop" /> and <see cref="StopSource" /> do not change.
    /// </summary>
    public decimal? BreakevenStop { get; set; }

    /// <summary>
    ///     When the exchange took the stop of the breakeven; null while the move is not confirmed.
    /// </summary>
    public DateTimeOffset? BreakevenAt { get; set; }

    /// <summary>
    ///     The stop in force: the breakeven once moved, otherwise the stop of the click.
    /// </summary>
    public decimal ActiveStop => BreakevenStop ?? Stop;

    /// <summary>
    ///     The trailing stop of the plan and why the exchange refused it (design.md, decision 6).
    /// </summary>
    public TrailingState Trailing { get; set; }

    public string? TrailingRefusal { get; set; }

    public TradeState State { get; private set; } = TradeState.Pending;

    /// <summary>
    ///     Why the trade was cancelled, is in error, or why the exchange refused its close.
    /// </summary>
    public string? Reason { get; set; }

    public TradeCloseReason? CloseReason { get; private set; }

    public TradeResult Numbers { get; private set; } = TradeResult.None;

    /// <summary>
    ///     The outcome of a closed trade in USDT; null for any other.
    /// </summary>
    public decimal? Result { get; private set; }

    /// <summary>
    ///     The result of the open position by the mark price and when it was counted.
    /// </summary>
    public decimal? Unrealised { get; set; }

    public DateTimeOffset? MarkedAt { get; set; }

    /// <summary>
    ///     Since when the exchange shows no position while the fills still hold some (design.md, decision 3).
    /// </summary>
    public DateTimeOffset? FlatSince { get; set; }

    public required DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? OpenedAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>
    ///     A trade in a state that holds its pair on its account: «Ждёт входа», «Открыта», «Закрывается», «Ошибка».
    /// </summary>
    public bool Holds => IsHolding(State);

    public static bool IsHolding(TradeState state)
    {
        return state is TradeState.Pending or TradeState.Open or TradeState.Closing or TradeState.Error;
    }

    /// <summary>
    ///     Counts the stop of a trade waiting for its entry or open anew by the limit of the loss <paramref name="percent" />
    ///     (change apply-loss-limit-to-open-trades, design.md, decision 2; spec trade-risk «Смена предела потери у открытых
    ///     сделок»): by the rule of the entry, <see cref="ProtectiveStop.Of" /> from the price of the click and the stop of the
    ///     idea, with the limit not beyond a step short of half the way to the liquidation at the leverage of the trade. The
    ///     limit is kept as given; a stop that changed is marked to be sent once the trade is open — a trade waiting for its
    ///     entry sends it with the entry. Whether anything changed.
    /// </summary>
    /// <exception cref="InvalidOperationException">The trade is neither waiting for its entry nor open.</exception>
    public bool Recount(decimal percent, decimal tickSize)
    {
        if (State is not (TradeState.Pending or TradeState.Open))
        {
            throw new InvalidOperationException($"The stop of a trade is counted anew only while it waits for its entry or is open, not {State}.");
        }

        (decimal price, StopSource source) = StopBy(percent, tickSize);
        bool changed = _lossLimit != percent;
        _lossLimit = percent;
        if (price == _stop)
        {
            return changed;
        }

        _stop = price;
        _stopSource = source;
        if (State == TradeState.Open)
        {
            StopMoved = true;
        }

        return true;
    }

    /// <summary>
    ///     The stop <see cref="Recount" /> would give the trade by the limit <paramref name="percent" />, and where it comes
    ///     from; the trade does not change.
    /// </summary>
    public (decimal Stop, StopSource Source) StopBy(decimal percent, decimal tickSize)
    {
        decimal half = 100m / (2 * Leverage) - (tickSize > 0 ? tickSize / ClickPrice * 100m : 0m);
        (decimal price, StopSource source, _) = ProtectiveStop.Of(Side, ClickPrice, IdeaStop, Math.Min(percent, half), tickSize);
        return (price, source);
    }

    /// <summary>
    ///     The trade as the store keeps it.
    /// </summary>
    public Trade Restore(TradeState state, string? reason, TradeCloseReason? closeReason, TradeResult numbers, decimal? result, DateTimeOffset? openedAt, DateTimeOffset? closedAt)
    {
        State = state;
        Reason = reason;
        CloseReason = closeReason;
        Numbers = numbers;
        Result = result;
        OpenedAt = openedAt;
        ClosedAt = closedAt;
        return this;
    }

    /// <summary>
    ///     Takes the numbers of all the fills of the trade and moves it by them (design.md, decisions 5 and 10): the first fill
    ///     of the entry opens it; a fill that makes the position bigger and is not the entry puts it in error; the fill that
    ///     brings what is held to nought closes it with its reason. A trade in error or ended only takes the numbers.
    /// </summary>
    public void Apply(IReadOnlyCollection<TradeFill> fills)
    {
        var numbers = TradeResult.Of(Side, fills);
        Numbers = numbers;
        if (State is TradeState.Closed or TradeState.Cancelled or TradeState.Error)
        {
            return;
        }

        if (State == TradeState.Pending && numbers.Entered > 0)
        {
            Move(TradeState.Open);
            OpenedAt = fills.Where(fill => fill.Kind == FillKind.Entry).Min(fill => fill.Time);
            Reason = null;
        }

        if (numbers.Increased)
        {
            Fail("позиция на бирже больше сделки: её увеличили не из стенда");
            return;
        }

        if (State is TradeState.Open or TradeState.Closing && numbers.Entered > 0 && numbers.Held == 0 && numbers.LastExit is { } last)
        {
            Close(last.Reason ?? TradeCloseReason.Exchange, last.Time, numbers.Result);
        }
    }

    /// <summary>
    ///     Moves the end of an open trade to <paramref name="until" />, cut to a whole second, earlier or later than the end of
    ///     its idea (change add-trade-window, design.md, decision 1). False, the end unchanged, when it is nearer than
    ///     <see cref="EndMargin" /> to <paramref name="now" /> or past.
    /// </summary>
    /// <exception cref="InvalidOperationException">The trade is not open.</exception>
    public bool MoveEnd(DateTimeOffset until, DateTimeOffset now)
    {
        if (State != TradeState.Open)
        {
            throw new InvalidOperationException($"The end of a trade moves only while it is open, not {State}.");
        }

        DateTimeOffset end = WholeSecond(until);
        if (end - now < EndMargin)
        {
            return false;
        }

        _until = end;
        return true;
    }

    /// <summary>
    ///     The moment cut to a whole second, as a moved end is kept.
    /// </summary>
    public static DateTimeOffset WholeSecond(DateTimeOffset moment)
    {
        return moment.AddTicks(-(moment.Ticks % TimeSpan.TicksPerSecond));
    }

    /// <summary>
    ///     A close order was written: the trade closes.
    /// </summary>
    public void StartClosing()
    {
        Move(TradeState.Closing);
    }

    /// <summary>
    ///     The exchange refused the close order: the trade stays open with the reason, and the close can be tried again.
    /// </summary>
    public void CloseRefused(string reason)
    {
        Move(TradeState.Open);
        Reason = reason;
    }

    /// <summary>
    ///     The entry did not happen.
    /// </summary>
    public void Cancel(string reason, DateTimeOffset at)
    {
        Move(TradeState.Cancelled);
        Reason = reason;
        ClosedAt = at;
    }

    /// <summary>
    ///     The position on the exchange does not match the trade: the bench leads it no more.
    /// </summary>
    public void Fail(string reason)
    {
        Move(TradeState.Error);
        Reason = reason;
    }

    /// <summary>
    ///     The trade is closed with the reason and the outcome.
    /// </summary>
    public void Close(TradeCloseReason reason, DateTimeOffset at, decimal result)
    {
        Move(TradeState.Closed);
        CloseReason = reason;
        ClosedAt = at;
        Result = result;
        Unrealised = null;
        FlatSince = null;
    }

    private void Move(TradeState to)
    {
        if (!Moves[State].Contains(to))
        {
            throw new InvalidOperationException($"A trade does not move from {State} to {to}.");
        }

        State = to;
    }
}
