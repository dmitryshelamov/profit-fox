namespace ProfitFox.Presentation.Contracts.Trades;

/// <summary>
///     The entry asked for (change take-idea-trades, design.md, decision 13): the idea, and the account and the amount in USDT —
///     empty ones are taken from the settings of the risk module.
/// </summary>
public sealed record EntryRequest(Guid IdeaId, Guid? AccountId, decimal? Amount);

/// <summary>
///     The entry by hand without an idea asked for (change add-manual-trades, design.md, decision 3): the perpetual pair of
///     Bybit, the side (<c>long</c> or <c>short</c>), the account and the amount in USDT — empty ones are taken from the settings
///     of the risk module —, and the stop, the target and the end in milliseconds the owner typed, each empty for none.
/// </summary>
public sealed record ManualEntryRequest(string Symbol, string Side, Guid? AccountId, decimal? Amount, decimal? Stop, decimal? Target, long? Until);

/// <summary>
///     «Сохранить срок» (change add-trade-window, design.md, decision 5): the new end of a trade on Bybit in milliseconds, or
///     the new duration of a trade on a share in trading time from the moment of its idea, in minutes (change
///     edit-share-trade-stop-and-end, design.md, decision 4) — one of them, the one of the exchange of the trade. «Без срока»:
///     <c>clear</c> takes the end of an open trade by hand away (change add-manual-trades, design.md, decision 4), with no
///     end given.
/// </summary>
public sealed record MoveTradeEndRequest(long? Until = null, long? TradingAfter = null, bool? Clear = null);

/// <summary>
///     «Сохранить стоп» (change hand-stop-over-loss-limit, design.md, decision 6): the stop of this trade set by hand, a price.
/// </summary>
public sealed record SetTradeHandStopRequest(decimal Stop);

/// <summary>
///     A level of the plan of a trade: the trigger and the share in percent.
/// </summary>
public sealed record TradeLevelRequest(decimal Trigger, decimal Share);

/// <summary>
///     «Сохранить план» (change edit-trade-stop-and-plan, design.md, decision 9): the levels to stand, without the filled
///     ones, and the trailing stop — both numbers or neither.
/// </summary>
public sealed record ChangeTradePlanRequest(IReadOnlyList<TradeLevelRequest> Levels, decimal? TrailingTrigger, decimal? TrailingDistance);

/// <summary>
///     A check before the entry: its code, whether it passed, and what the dialog shows.
/// </summary>
public sealed record EntryCheckResponse(string Code, bool Passed, string Text);

/// <summary>
///     A level of the plan in the count of an entry (change add-profit-protection, spec trade-profit-protection «План в
///     расчёте входа»): its number, trigger and share in percent, its price and quantity — empty when the pair has no price
///     or rules —, and why it would not be placed.
/// </summary>
public sealed record ProfitLevelPriceResponse(int Number, decimal Trigger, decimal Share, decimal? Price, decimal? Quantity, string? Skip);

/// <summary>
///     The plan of the protection of the profit in the count of an entry: <c>off</c> while switched off, <c>empty</c> when no
///     part is set, <c>planned</c>; the trigger of the breakeven in percent and in the price and the breakeven; the levels; the
///     trigger and the distance of the trailing stop in percent, its start and its distance in the price. Prices are
///     estimated from the price now.
/// </summary>
public sealed record EntryProfitPlanResponse(
    string State,
    decimal? BreakevenTrigger,
    decimal? BreakevenTriggerPrice,
    decimal? BreakevenPrice,
    IReadOnlyList<ProfitLevelPriceResponse> Levels,
    decimal? TrailingTrigger,
    decimal? TrailingDistance,
    decimal? TrailingActivePrice,
    decimal? TrailingDistancePrice);

/// <summary>
///     The count of an entry (spec idea-trades «Расчёт перед входом»): the side (<c>long</c>, <c>short</c>), the price now,
///     the amount, the leverage, the quantity, the value of the position and its margin; the entry, stop and target of the idea;
///     the stop of the trade, where it comes from (<c>idea</c>, <c>limit</c>) and the price at the limit, the target, their
///     distances from the price now as signed fractions; the loss at the stop and the profit at the target with fees; the
///     estimated liquidation, the free USDT needed, the end in milliseconds; the account and its free USDT; every check and
///     whether all passed; and the plan of the protection of the profit (change add-profit-protection).
/// </summary>
public sealed record EntryPreviewResponse(
    string Side,
    decimal Price,
    decimal Amount,
    int Leverage,
    decimal Quantity,
    decimal Value,
    decimal Margin,
    decimal? IdeaEntry,
    decimal? IdeaStop,
    decimal? IdeaTarget,
    decimal? Stop,
    string? StopSource,
    decimal? LimitStop,
    decimal? StopDistance,
    decimal? Target,
    decimal? TargetDistance,
    decimal? LossAtStop,
    decimal? ProfitAtTarget,
    decimal Liquidation,
    decimal Needed,
    long? Until,
    Guid? AccountId,
    string? AccountName,
    decimal? Free,
    IReadOnlyList<EntryCheckResponse> Checks,
    bool Passed,
    EntryProfitPlanResponse ProfitPlan,
    string Exchange = "bybit",
    string Currency = "USDT",
    long? Lots = null,
    decimal? Lot = null,
    string? Company = null,
    long? TradingLeft = null,
    bool UntilKnown = true,
    long? Opens = null);

/// <summary>
///     The entry was refused: the checks that did not pass.
/// </summary>
public sealed record EntryRefusedResponse(IReadOnlyList<EntryCheckResponse> Checks);

/// <summary>
///     An order of a level of the plan of a trade (change add-profit-protection): the number of the level, its price and
///     quantity, where it is (<c>pending</c>, <c>sent</c>, <c>filled</c>, <c>rejected</c>, <c>cancelled</c>) and why it was not
///     placed or was refused.
/// </summary>
public sealed record TradeLevelResponse(int Level, decimal? Price, decimal Quantity, string Status, string? Refusal, decimal? Trigger, decimal? Share);

/// <summary>
///     A trade by an idea (spec idea-trades «Раздел „Сделки“»): its idea as it was at the click, the account by id — empty once
///     removed — and name, the amount and the leverage, the price of the click, the quantity of the entry and what is held,
///     the stop with its source (<c>idea</c>, <c>limit</c>, or <c>hand</c> for one set by hand — change
///     hand-stop-over-loss-limit), the target; the state (<c>pending</c>, <c>open</c>, <c>closing</c>, <c>closed</c>,
///     <c>cancelled</c>, <c>error</c>) with its reason and the reason of the close (<c>target</c>, <c>stop</c>, <c>time</c>,
///     <c>manual</c>, <c>halt</c>, <c>no-stop</c>, <c>liquidation</c>, <c>adl</c>, <c>exchange</c>); the mean prices of the entry
///     and the exit, the fees, the funding, the outcome in USDT and as a fraction of the amount, the result now and when it was
///     counted; the moments of the click, the entry and the close; the end of the trade and the end of its idea at the click,
///     apart once the owner moved the end (change add-trade-window); and the outcome of its idea as a fraction. Moments are in
///     milliseconds. Of the protection of the profit (change add-profit-protection, design.md, decision 9): the stop in force,
///     whether it is the breakeven, the orders of the levels — given by the list; empty for a trade without them —, the
///     trailing stop (<c>placed</c>, <c>refused</c>, empty for none) with its refusal, and the share of the quantity at the
///     entry still held. A reason of the close may also be <c>breakeven</c>, <c>trailing</c> or <c>milestone</c>. A trade on a
///     share (change edit-share-trade-stop-and-end, design.md, decision 4) gives the duration of its idea and its own one in
///     trading time, in minutes — the own one empty while it ends by its idea —, and the length of the main session of the
///     trading day now or the next one in minutes. A trade by hand without an idea (change add-manual-trades, design.md,
///     decision 5) is <c>manual</c>: its idea, strategy, version, timeframe, moment, end and entry of the idea and its outcome
///     are empty, its end too when it has none, and its source <c>idea</c> is the stop typed at the entry.
/// </summary>
public sealed record TradeResponse(
    Guid Id,
    Guid? IdeaId,
    string Symbol,
    string Side,
    string? Strategy,
    int? Version,
    string? Timeframe,
    long? IdeaMoment,
    long? Until,
    long? IdeaUntil,
    decimal? IdeaEntry,
    Guid? AccountId,
    string AccountName,
    decimal Amount,
    int Leverage,
    decimal ClickPrice,
    decimal Quantity,
    decimal Held,
    decimal Stop,
    string StopSource,
    decimal? Target,
    string State,
    string? Reason,
    string? CloseReason,
    decimal? EntryPrice,
    decimal? ExitPrice,
    decimal Fees,
    decimal Funding,
    decimal? Result,
    decimal? ResultShare,
    decimal? Unrealised,
    long? MarkedAt,
    long CreatedAt,
    long? OpenedAt,
    long? ClosedAt,
    double? IdeaResult,
    decimal ActiveStop,
    bool Breakeven,
    IReadOnlyList<TradeLevelResponse> Levels,
    string? Trailing,
    string? TrailingRefusal,
    decimal? HeldShare,
    decimal? IdeaStop,
    bool StopMoved,
    string? StopRefusal,
    decimal? LimitStop,
    decimal? BreakevenTrigger,
    decimal? TrailingTrigger,
    decimal? TrailingDistance,
    decimal? BreakevenPrice,
    decimal TotalAmount,
    IReadOnlyList<TradeAddResponse> Adds,
    string Exchange = "bybit",
    string Currency = "USDT",
    decimal Lot = 1m,
    string? Company = null,
    bool FeeEstimated = false,
    bool FeeUnconfirmed = false,
    long? TradingLeft = null,
    string? Waiting = null,
    long? WaitingUntil = null,
    IReadOnlyList<TradeStopOrderResponse>? StopOrders = null,
    long? IdeaAfter = null,
    long? TradingAfter = null,
    long? SessionMinutes = null,
    bool Manual = false);

/// <summary>
///     An add to the position of a trade (change add-to-trade, design.md, decision 9): when it was written in milliseconds,
///     the sum in USDT, the quantity, the mean price of its fills — empty before the first —, where it is (<c>pending</c>,
///     <c>sent</c>, <c>filled</c>, <c>rejected</c>, <c>cancelled</c>) and why it was cancelled or refused.
/// </summary>
public sealed record TradeAddResponse(long At, decimal Amount, decimal Quantity, decimal? Price, string State, string? Reason);

/// <summary>
///     The add to the position of an open trade asked for (change add-to-trade, design.md, decision 9): the sum in USDT.
/// </summary>
public sealed record AddRequest(decimal Amount);

/// <summary>
///     A level of the plan of a trade in the count of an add: its number and trigger in percent, the price and the quantity of
///     its order standing now — empty when there is none — and the ones it would have after the add.
/// </summary>
public sealed record AddLevelResponse(int Level, decimal Trigger, decimal? PriceBefore, decimal? QuantityBefore, decimal PriceAfter, decimal QuantityAfter);

/// <summary>
///     The count of an add to an open trade (change add-to-trade, design.md, decision 2; spec idea-trades «Расчёт добавки»):
///     the side, the price now, the sum, the leverage, the quantity, the value and the margin of the add; the amount of the
///     trade, the quantity held and the mean price of the entry before and after it; the stop now and after with their
///     sources (<c>idea</c>, <c>limit</c>, <c>hand</c>) and the limit of the loss in percent; the loss at the stop after for the
///     whole position before the fees and with them, the target and the profit at it with the fees; the estimated liquidation,
///     the free USDT needed, how much the trade may still grow by the limit of the amount of a trade; the levels of the plan;
///     the free USDT of the account; every check and whether all passed.
/// </summary>
public sealed record AddPreviewResponse(
    string Side,
    decimal Price,
    decimal Amount,
    int Leverage,
    decimal Quantity,
    decimal Value,
    decimal Margin,
    decimal AmountBefore,
    decimal AmountAfter,
    decimal HeldBefore,
    decimal HeldAfter,
    decimal? AverageBefore,
    decimal? AverageAfter,
    decimal StopBefore,
    string StopSourceBefore,
    decimal StopAfter,
    string StopSourceAfter,
    decimal? LossLimit,
    decimal? LossAtStopGross,
    decimal? LossAtStop,
    decimal? Target,
    decimal? ProfitAtTarget,
    decimal Liquidation,
    decimal Needed,
    decimal? AmountLeft,
    IReadOnlyList<AddLevelResponse> Levels,
    decimal? Free,
    IReadOnlyList<EntryCheckResponse> Checks,
    bool Passed);

/// <summary>
///     A stop order of a trade on a share at the broker (change take-moex-idea-trades, design.md, decision 12): its kind
///     (<c>stop</c> or <c>target</c>), price, quantity in shares, state and the refusal or the note kept with it.
/// </summary>
public sealed record TradeStopOrderResponse(string Kind, decimal? Price, decimal Quantity, string Status, string? Refusal);

/// <summary>
///     An order of a trade in its feed of events (change add-trade-events, design.md, decision 3) as it is now: its number,
///     purpose (<c>entry</c>, <c>close</c>, <c>milestone</c>), the reason of a close, the number of its level, its quantity,
///     the price of a limit order — empty for a market one —, where it is (<c>pending</c>, <c>sent</c>, <c>filled</c>,
///     <c>rejected</c>, <c>cancelled</c>), how many sends were tried, and why the exchange refused it.
/// </summary>
public sealed record TradeEventOrderResponse(int Number, string Purpose, string? Reason, int? Level, decimal Quantity, decimal? Price, string Status, int Attempts, string? Refusal);

/// <summary>
///     A fill of a trade in its feed of events: its side, what it is to the trade (<c>entry</c>, <c>exit</c>, <c>increase</c>,
///     <c>funding</c>), the reason of an exit as a reason of the close, its price, quantity and fee, and whether it was restored
///     from the snapshot of the position.
/// </summary>
public sealed record TradeEventFillResponse(string Side, string Kind, string? Reason, decimal Price, decimal Quantity, decimal Fee, bool Snapshot);

/// <summary>
///     An event of the feed of a trade (change add-trade-events, design.md, decision 3) at its moment in milliseconds. Its kind:
///     <c>click</c> with the amount, the leverage and the price of the click; <c>order-written</c>, <c>order-accepted</c>,
///     <c>order-rejected</c>, <c>order-cancelled</c>, or <c>order-state</c> — an order written before the bench kept its
///     moments, at its write with its state now — with the order; <c>fill</c> with the fill; <c>funding</c> with the fill and
///     what the account got — below nought paid; <c>closed</c> with the reason of the close; <c>cancelled</c> with the reason
///     in words. Fields an event does not have are empty.
/// </summary>
public sealed record TradeEventResponse(
    long At,
    string Kind,
    decimal? Amount,
    int? Leverage,
    decimal? Price,
    TradeEventOrderResponse? Order,
    TradeEventFillResponse? Fill,
    decimal? Funding,
    string? Reason);

/// <summary>
///     The feed of a trade, oldest first, and under it the fees of its fills and the funding paid to the account — the numbers
///     of the summary of its window (spec idea-trades «Итоги ленты событий»).
/// </summary>
public sealed record TradeEventsResponse(IReadOnlyList<TradeEventResponse> Events, decimal Fees, decimal Funding);

/// <summary>
///     A page of trades, the number of all of its tab, the page and its size, the numbers of the open and of the closed, and
///     over all the closed trades the sum of their outcomes in USDT — net of fees, with funding — and the sum of their fees,
///     and over the open trades the sum of their unrealised results now in USDT.
/// </summary>
public sealed record TradePageResponse(
    IReadOnlyList<TradeResponse> Items,
    int Total,
    int Page,
    int PageSize,
    int Open,
    int Closed,
    decimal ClosedResult,
    decimal ClosedFees,
    decimal OpenUnrealised,
    decimal ShareClosedResult = 0m,
    decimal ShareClosedFees = 0m,
    decimal ShareOpenUnrealised = 0m,
    bool? SessionOpen = null,
    long? Opens = null);

/// <summary>
///     A trade a new limit of the loss would give another stop (change apply-loss-limit-to-open-trades, design.md, decision
///     6): its pair and side, its stop now and the new one with its source (<c>idea</c>, <c>limit</c>), whether it would
///     close by the market by the price now, the move of the price now from the price of the click in percent — below nought
///     against the trade —, and whether Bybit gave the price.
/// </summary>
public sealed record LossLimitPreviewResponse(
    Guid TradeId,
    string Symbol,
    string Side,
    decimal Stop,
    decimal NewStop,
    string NewSource,
    bool Closes,
    decimal? LossPercent,
    bool PriceKnown);
