using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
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

    public const string Usdt = "USDT";

    public const string Rub = "RUB";

    private DateTimeOffset? _until;
    private TimeSpan? _tradingAfter;
    private decimal _amount;
    private decimal _quantity;
    private decimal _stop;
    private StopSource _stopSource;
    private decimal? _lossLimit;
    private decimal? _ideaStop;
    private ProfitPlan _plan = ProfitPlan.None;
    private decimal? _limitBase;
    private decimal _addedAmount;

    public required Guid Id { get; init; }

    /// <summary>
    ///     The idea the trade was entered by; null for a trade entered by hand without an idea (change add-manual-trades,
    ///     design.md, decision 1), whose strategy, version, timeframe, moment, end and entry of the idea are null too.
    /// </summary>
    public Guid? IdeaId { get; init; }

    /// <summary>
    ///     A trade entered by hand without an idea from the page of a pair (change add-manual-trades; spec manual-trades): only
    ///     on Bybit, its stop typed at the entry kept in <see cref="IdeaStop" />, maybe without an end.
    /// </summary>
    public bool Manual => IdeaId is null;

    public required string Symbol { get; init; }

    /// <summary>
    ///     The exchange of the trade (change take-moex-idea-trades, design.md, decision 2): Bybit for the trades before it.
    /// </summary>
    public Exchange Exchange { get; init; } = Exchange.Bybit;

    /// <summary>
    ///     The <c>uid</c> of the share at T-Invest; null for a trade on Bybit.
    /// </summary>
    public string? InstrumentUid { get; init; }

    /// <summary>
    ///     The shares in a lot of the share at the click; 1 for a trade on Bybit. The quantity of the trade is in shares, a
    ///     whole number of lots.
    /// </summary>
    public decimal Lot { get; init; } = 1m;

    /// <summary>
    ///     The currency of the amount and the result: <c>USDT</c> on Bybit, <c>RUB</c> for a share.
    /// </summary>
    public string Currency { get; init; } = Usdt;

    /// <summary>
    ///     The rate of the fee of the broker of the risk set at the click: the fee of a fill of a share is estimated by it until
    ///     the broker tells it (design.md, decision 8). Null on Bybit.
    /// </summary>
    public decimal? FeeRate { get; init; }

    /// <summary>
    ///     The duration of the idea in trading time (change add-moex-ideas): the end of a trade on a share comes once the main
    ///     session traded this long after the moment of the idea (design.md, decision 3). Null on Bybit.
    /// </summary>
    public TimeSpan? IdeaAfter { get; init; }

    /// <summary>
    ///     The own duration of a trade on a share in trading time from the moment of the idea, once the owner moved its end
    ///     (change edit-share-trade-stop-and-end, design.md, decision 4); null while it ends by the duration of its idea.
    /// </summary>
    public TimeSpan? TradingAfter
    {
        get => _tradingAfter;
        init => _tradingAfter = value;
    }

    /// <summary>
    ///     The duration of a trade on a share in trading time from the moment of the idea: its own, or else that of its idea.
    ///     Null on Bybit.
    /// </summary>
    public TimeSpan? TradingDuration => _tradingAfter ?? IdeaAfter;

    /// <summary>
    ///     Whether the trade is on a share at T-Invest.
    /// </summary>
    public bool OnShare => Exchange == Exchange.TInvest;

    public required TradeSide Side { get; init; }

    public Guid? StrategyId { get; init; }

    public string? Strategy { get; init; }

    public int? Version { get; init; }

    public TimeSpan? Timeframe { get; init; }

    /// <summary>
    ///     The moment of the idea and its end at the click, kept once the end of the trade was moved.
    /// </summary>
    public DateTimeOffset? IdeaMoment { get; init; }

    public DateTimeOffset? IdeaUntil { get; init; }

    /// <summary>
    ///     The end of the trade: the end of its idea at the click, until <see cref="MoveEnd" /> moves it. Null for a trade by
    ///     hand without an end (change add-manual-trades, design.md, decision 4): no end closes it.
    /// </summary>
    public DateTimeOffset? Until
    {
        get => _until;
        init => _until = value;
    }

    /// <summary>
    ///     The entry the idea showed at the click.
    /// </summary>
    public decimal? IdeaEntry { get; init; }

    /// <summary>
    ///     Null once the account was removed; its name stays.
    /// </summary>
    public Guid? AccountId { get; init; }

    public required string AccountName { get; init; }

    public required decimal Amount
    {
        get => _amount;
        init => _amount = value;
    }

    public required int Leverage { get; init; }

    public required decimal ClickPrice { get; init; }

    /// <summary>
    ///     The price the limit of the loss of the trade is counted from (change add-to-trade, design.md, decision 4): the price
    ///     of the click, and after an add the new mean price of the entry when it is on the side of the profit from the last one.
    /// </summary>
    public decimal LimitBase
    {
        get => _limitBase ?? ClickPrice;
        init => _limitBase = value;
    }

    /// <summary>
    ///     The sum of the sums of the adds to the position that wait, were sent or filled (change add-to-trade, design.md,
    ///     decision 7); an add cancelled or refused takes its sum back.
    /// </summary>
    public decimal AddedAmount
    {
        get => _addedAmount;
        init => _addedAmount = value;
    }

    /// <summary>
    ///     The amount of the trade with its adds: the amount at the entry and the sums of the adds (change add-to-trade,
    ///     design.md, decision 7). The limits and the state of the risk count it.
    /// </summary>
    public decimal TotalAmount => _amount + _addedAmount;

    /// <summary>
    ///     The quantity of the entry order.
    /// </summary>
    public required decimal Quantity
    {
        get => _quantity;
        init => _quantity = value;
    }

    /// <summary>
    ///     The stop of the loss and where it comes from: counted at the click, anew by <see cref="Recount" />, set by hand by
    ///     <see cref="SetHandStop" /> and back to the limit by <see cref="DropHandStop" />.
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
    ///     null when the idea had none or it is not known (change apply-loss-limit-to-open-trades, design.md, decision 1). For
    ///     a trade by hand, the stop typed at the entry — «ваш стоп» — or null when none was typed (change add-manual-trades,
    ///     design.md, decision 2): it is counted by the limit exactly as the stop of an idea.
    /// </summary>
    public decimal? IdeaStop
    {
        get => _ideaStop;
        init => _ideaStop = value;
    }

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

    /// <summary>
    ///     Why the exchange refused the last stop sent anew (change edit-trade-stop-and-plan, design.md, decision 5); null once
    ///     one is taken or the stop changes again.
    /// </summary>
    public string? StopRefusal { get; set; }

    public decimal? Target { get; init; }

    public required TimeSpan EntryWait { get; init; }

    public required int StopAttempts { get; init; }

    public int StopFailures { get; set; }

    /// <summary>
    ///     The plan of the protection of the profit the trade got at the click and keeps: <see cref="ProfitPlan.None" /> for a
    ///     trade led without it (design.md, decision 2).
    /// </summary>
    public ProfitPlan Plan
    {
        get => _plan;
        init => _plan = value;
    }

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
    ///     The stop of the trade is in force rather than the breakeven (change edit-trade-stop-and-plan, design.md, decision 3):
    ///     no breakeven was moved to, or the stop is nearer the price on the side of the profit than the breakeven.
    /// </summary>
    public bool StopInForce => BreakevenStop is not { } breakeven || (Stop - breakeven) * (int)Side > 0;

    /// <summary>
    ///     The stop in force: the nearer to the price, on the side of the profit, of the stop of the trade and the breakeven.
    /// </summary>
    public decimal ActiveStop => StopInForce ? Stop : BreakevenStop!.Value;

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
    ///     Checks the trade is whole (change add-manual-trades, design.md, decision 1): the fields of the idea all given or all
    ///     null, a trade without an idea only on Bybit, and a trade by an idea with an end. The trade itself.
    /// </summary>
    /// <exception cref="InvalidOperationException">The trade is not whole.</exception>
    public Trade Checked()
    {
        bool[] given = [IdeaId is not null, StrategyId is not null, Strategy is not null, Version is not null, Timeframe is not null, IdeaMoment is not null, IdeaUntil is not null, IdeaEntry is not null];
        if (given.Distinct().Count() > 1)
        {
            throw new InvalidOperationException($"A trade has all the fields of its idea or none of them, not some: trade {Id}.");
        }

        if (Manual && Exchange != Exchange.Bybit)
        {
            throw new InvalidOperationException($"A trade without an idea is only on Bybit, not on {Exchange}: trade {Id}.");
        }

        if (!Manual && _until is null)
        {
            throw new InvalidOperationException($"A trade by an idea always has an end: trade {Id}.");
        }

        return this;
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
    ///     from; the trade does not change. A stop set by hand stays as it is (change hand-stop-over-loss-limit, design.md,
    ///     decision 3).
    /// </summary>
    public (decimal Stop, StopSource Source) StopBy(decimal percent, decimal tickSize)
    {
        return _stopSource == StopSource.Hand ? (_stop, StopSource.Hand) : RiskStop(percent, tickSize);
    }

    /// <summary>
    ///     Takes the stop set by hand of this open trade back to «Риск» (change hand-stop-over-loss-limit, design.md, decision
    ///     4; spec trade-risk «Вернуть стоп к риску»): with the limit <paramref name="percent" />, the stop of the trade by the
    ///     rule of the entry — the nearer of the stop of the idea at the click and the limit from the price of the click — and
    ///     the limit kept; without one, the stop of the idea on the step of the price. The new stop is marked to be sent and
    ///     forgets the last refusal.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    ///     The trade is not open, its stop is not set by hand, or there is neither a limit nor a stop of the idea.
    /// </exception>
    public void DropHandStop(decimal? percent, decimal tickSize)
    {
        if (State != TradeState.Open || _stopSource != StopSource.Hand)
        {
            throw new InvalidOperationException($"Only the stop set by hand of an open trade goes back to the limit of the loss, not one from {_stopSource} of a trade {State}.");
        }

        if (percent is { } limit)
        {
            (_stop, _stopSource) = RiskStop(limit, tickSize);
            _lossLimit = limit;
        }
        else if (_ideaStop is { } idea)
        {
            _stop = ProtectiveStop.ToStep(idea, tickSize, MidpointRounding.AwayFromZero);
            _stopSource = StopSource.Idea;
        }
        else
        {
            throw new InvalidOperationException("Without a limit of the loss and a stop of the idea the stop of a trade has nothing to go back to.");
        }

        StopMoved = true;
        StopRefusal = null;
    }

    // The stop by the rule of the entry from the stop of the idea at the click and the limit, as if none were set by hand.
    private (decimal Stop, StopSource Source) RiskStop(decimal percent, decimal tickSize)
    {
        // A stop of the idea on the side of the profit from the price of the click is nearer than any limit (change
        // edit-trade-stop-and-plan, design.md, decision 2): only the owner sets one, and it stands as it is.
        return RiskStop(LimitBase, percent, tickSize);
    }

    // The stop by the rule of the entry with the limit counted from the price base.
    private (decimal Stop, StopSource Source) RiskStop(decimal limitBase, decimal percent, decimal tickSize)
    {
        if (IdeaStop is { } own && (limitBase - own) * (int)Side <= 0)
        {
            return (ProtectiveStop.ToStep(own, tickSize, MidpointRounding.AwayFromZero), StopSource.Idea);
        }

        (decimal price, StopSource source, _) = ProtectiveStop.Of(Side, limitBase, IdeaStop, Capped(limitBase, percent, tickSize), tickSize);
        return (price, source);
    }

    /// <summary>
    ///     The price of the limit of the loss <paramref name="percent" /> from the price of the click, as <see cref="StopBy" />
    ///     counts it (change edit-trade-stop-and-plan, design.md, decision 9): the window tells it before a stop of the idea is
    ///     saved.
    /// </summary>
    public decimal LimitStop(decimal percent, decimal tickSize)
    {
        return ProtectiveStop.Of(Side, LimitBase, null, Capped(LimitBase, percent, tickSize), tickSize).LimitPrice;
    }

    // The limit not beyond a step short of half the way to the liquidation at the leverage of the trade.
    private decimal Capped(decimal limitBase, decimal percent, decimal tickSize)
    {
        decimal half = 100m / (2 * Leverage) - (tickSize > 0 ? tickSize / limitBase * 100m : 0m);
        return Math.Min(percent, half);
    }

    /// <summary>
    ///     The price base of the limit and the stop this trade would have once an add took its mean price of the entry to
    ///     <paramref name="average" /> (change add-to-trade, design.md, decision 4; spec trade-risk «Стоп после добавки»): the
    ///     base moves to the new mean only on the side of the profit; the stop is counted from it by the rule of the entry with
    ///     the limit <paramref name="percent" />, and only comes nearer — a stop set by hand, a stop with no limit to count by,
    ///     and a stop the new count would take farther stay as they are. The trade does not change.
    /// </summary>
    public (decimal LimitBase, decimal Stop, StopSource Source) AfterAdd(decimal average, decimal? percent, decimal tickSize)
    {
        decimal limitBase = (average - LimitBase) * (int)Side > 0 ? average : LimitBase;
        if (_stopSource == StopSource.Hand || percent is not { } limit)
        {
            return (limitBase, _stop, _stopSource);
        }

        (decimal stop, StopSource source) = RiskStop(limitBase, limit, tickSize);
        return (stop - _stop) * (int)Side > 0 || (stop == _stop && source == _stopSource) ? (limitBase, stop, source) : (limitBase, _stop, _stopSource);
    }

    /// <summary>
    ///     An add to the position of this open trade filled and took its mean price of the entry to <paramref name="average" />
    ///     (change add-to-trade, design.md, decision 4): the base of the limit and the stop become those of
    ///     <see cref="AfterAdd" />, the limit is kept, and a stop that moved is marked to be sent and forgets the last refusal.
    ///     Whether the stop moved.
    /// </summary>
    /// <exception cref="InvalidOperationException">The trade is not open.</exception>
    public bool Added(decimal average, decimal tickSize, decimal? percent)
    {
        if (State != TradeState.Open)
        {
            throw new InvalidOperationException($"An add counts the stop of a trade anew only while it is open, not {State}.");
        }

        (decimal limitBase, decimal stop, StopSource source) = AfterAdd(average, percent, tickSize);
        _limitBase = limitBase;
        if (stop == _stop && source == _stopSource)
        {
            return false;
        }

        _stop = stop;
        _stopSource = source;
        _lossLimit = percent ?? _lossLimit;
        StopMoved = true;
        StopRefusal = null;
        return true;
    }

    /// <summary>
    ///     An add of <paramref name="amount" /> to the position of this open trade was written (change add-to-trade, design.md,
    ///     decision 7): the amount of the trade grows by it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The trade is not open, or the sum is not above nought.</exception>
    public void AddOrdered(decimal amount)
    {
        if (State != TradeState.Open || OnShare)
        {
            throw new InvalidOperationException($"Only an open trade on Bybit takes an add to its position, not one {State} on {Exchange}.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        _addedAmount += amount;
    }

    /// <summary>
    ///     An add of <paramref name="amount" /> was cancelled or refused before it filled (change add-to-trade, design.md,
    ///     decision 7): the amount of the trade takes it back.
    /// </summary>
    public void AddDropped(decimal amount)
    {
        _addedAmount = Math.Max(0m, _addedAmount - amount);
    }

    /// <summary>
    ///     Sets the stop of this open trade by hand (change hand-stop-over-loss-limit, design.md, decision 2; spec trade-risk
    ///     «Стоп идеи сделки»): the price on the step of the pair is the stop of the trade as it is, from
    ///     <see cref="StopSource.Hand" />; no limit of the loss cuts it or counts it anew. The stop of the idea at the click and
    ///     the limit stay. A stop or a source that changed is marked to be sent and forgets the last refusal. Whether anything
    ///     changed.
    /// </summary>
    /// <exception cref="InvalidOperationException">The trade is not open.</exception>
    public bool SetHandStop(decimal stop, decimal tickSize)
    {
        if (State != TradeState.Open)
        {
            throw new InvalidOperationException($"The stop of a trade is set by hand only while it is open, not {State}.");
        }

        decimal rounded = ProtectiveStop.ToStep(stop, tickSize, MidpointRounding.AwayFromZero);
        if (rounded == _stop && _stopSource == StopSource.Hand)
        {
            return false;
        }

        _stop = rounded;
        _stopSource = StopSource.Hand;
        StopMoved = true;
        StopRefusal = null;
        return true;
    }

    /// <summary>
    ///     Replaces the levels and the trailing stop of the plan of this open trade (change edit-trade-stop-and-plan, design.md,
    ///     decision 6; spec trade-profit-protection «План сделки»): <paramref name="levels" /> are all of them, the filled ones
    ///     first; the trigger of the breakeven stays. Numbers of the trailing stop that changed send it anew — or clear the one
    ///     the exchange holds when there are none — and forget its refusal.
    /// </summary>
    /// <exception cref="InvalidOperationException">The trade is not open.</exception>
    public void ChangePlan(IReadOnlyList<ProfitLevel> levels, decimal? trailingTrigger, decimal? trailingDistance)
    {
        if (State != TradeState.Open)
        {
            throw new InvalidOperationException($"The plan of a trade changes only while it is open, not {State}.");
        }

        bool trailingChanged = _plan.TrailingTrigger != trailingTrigger || _plan.TrailingDistance != trailingDistance;
        _plan = _plan with { Levels = [.. levels], TrailingTrigger = trailingTrigger, TrailingDistance = trailingDistance };
        if (!trailingChanged)
        {
            return;
        }

        TrailingRefusal = null;
        Trailing = _plan.Trailing || Trailing is TrailingState.None or TrailingState.Refused ? TrailingState.None : TrailingState.Clearing;
    }

    /// <summary>
    ///     The trade as the store keeps it.
    /// </summary>
    public Trade Restore(TradeState state, string? reason, TradeCloseReason? closeReason, TradeResult numbers, decimal? result, DateTimeOffset? openedAt, DateTimeOffset? closedAt)
    {
        Checked();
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
    ///     Counts the numbers of the trade anew from its fills after a fee of the broker or a charge for the carry came (change
    ///     take-moex-idea-trades, design.md, decision 8): the state does not change, and the result of a closed trade follows.
    /// </summary>
    public void Reprice(IReadOnlyCollection<TradeFill> fills)
    {
        Numbers = TradeResult.Of(Side, fills);
        if (State == TradeState.Closed)
        {
            Result = Numbers.Result;
        }
    }

    /// <summary>
    ///     Makes a trade whose entry the exchange ended short as large as what it executed (change take-moex-idea-trades, fourth
    ///     round of the review, finding 4): the quantity is <paramref name="executed" />, and the amount follows by the share.
    ///     The limits, the result in percent, the carry and the check of a position larger than the trade count by them.
    /// </summary>
    /// <exception cref="InvalidOperationException">The quantity would grow or be nought.</exception>
    public void EndEntryAt(decimal executed)
    {
        if (executed <= 0 || executed > _quantity)
        {
            throw new InvalidOperationException($"The quantity of a trade only shrinks to what its entry executed: {executed} of {_quantity}.");
        }

        _amount = decimal.Round(_amount * executed / _quantity, 2);
        _quantity = executed;
    }

    /// <summary>
    ///     Moves the end of an open trade to <paramref name="until" />, cut to a whole second, earlier or later than the end of
    ///     its idea (change add-trade-window, design.md, decision 1); a trade by hand without an end gets one (change
    ///     add-manual-trades, design.md, decision 4). False, the end unchanged, when it is nearer than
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
    ///     Takes the end of an open trade by hand away (change add-manual-trades, design.md, decision 4; spec manual-trades
    ///     «Срок в окне ручной сделки»): no end closes it then. Whether anything changed.
    /// </summary>
    /// <exception cref="InvalidOperationException">The trade is by an idea, or not open.</exception>
    public bool ClearEnd()
    {
        if (!Manual)
        {
            throw new InvalidOperationException("The end of a trade by an idea is not taken away.");
        }

        if (State != TradeState.Open)
        {
            throw new InvalidOperationException($"The end of a trade is taken away only while it is open, not {State}.");
        }

        bool changed = _until is not null;
        _until = null;
        return changed;
    }

    /// <summary>
    ///     Moves the end of an open trade on a share in trading time (change edit-share-trade-stop-and-end, design.md, decision
    ///     4; spec idea-trades «Срок сделки по акции продлевается»): its duration from the moment of the idea becomes
    ///     <paramref name="after" /> — none of its own when it is that of the idea —, and <see cref="Until" /> the estimate of the
    ///     calendar <paramref name="until" />. False, the end unchanged, when less than <see cref="EndMargin" /> of trading time
    ///     is left after <paramref name="elapsed" />, the trading time since the moment of the idea.
    /// </summary>
    /// <exception cref="InvalidOperationException">The trade is not open, or not on a share.</exception>
    public bool MoveShareEnd(TimeSpan after, TimeSpan elapsed, DateTimeOffset until)
    {
        if (State != TradeState.Open || !OnShare || IdeaAfter is not { } idea)
        {
            throw new InvalidOperationException($"The end of a trade moves in trading time only while it is open and on a share, not {State} on {Exchange}.");
        }

        if (after - elapsed < EndMargin)
        {
            return false;
        }

        _tradingAfter = after == idea ? null : after;
        _until = WholeSecond(until);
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
