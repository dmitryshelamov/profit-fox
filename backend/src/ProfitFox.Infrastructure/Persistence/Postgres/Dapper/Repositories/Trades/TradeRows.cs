using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Trades;

/// <summary>
///     The rows of <c>trades</c>, <c>trade_orders</c> and <c>trade_fills</c> and their columns: states, sides, reasons and
///     kinds as words, the timeframe by its name; the plan of the protection of the profit as in
///     <see cref="ProfitPlanColumns" />. Every change writes the end of the trade back, since the owner may move it (change
///     add-trade-window, design.md, decision 2), and its stop with its source, the limit it was counted by and its mark to be
///     sent, since a new limit of the loss counts the stop anew (change apply-loss-limit-to-open-trades, design.md, decision 2).
///     A trade by hand keeps the fields of its idea and maybe its end empty (change add-manual-trades, design.md, decision 1).
///     The base of the limit and the sum of the adds are written back too, and an add keeps its sum and price at the click
///     (change add-to-trade, design.md, Migration Plan).
/// </summary>
internal static class TradeRows
{
    public const string Holding = "('pending', 'open', 'closing', 'error')";

    public const string TradeColumns =
        """
        t.id AS "Id", t.idea_id AS "IdeaId", t.symbol AS "Symbol", t.side AS "Side", t.strategy_id AS "StrategyId", t.strategy_name AS "Strategy",
        t.strategy_version AS "Version", t.timeframe AS "Timeframe", t.idea_moment AS "IdeaMoment", t.idea_until AS "IdeaUntil", t.until AS "Until",
        t.idea_entry AS "IdeaEntry",
        t.account_id AS "AccountId", t.account_name AS "AccountName", t.amount AS "Amount", t.leverage AS "Leverage", t.click_price AS "ClickPrice",
        t.quantity AS "Quantity", t.stop AS "Stop", t.stop_source AS "StopSource", t.target AS "Target", t.state AS "State", t.reason AS "Reason",
        t.close_reason AS "CloseReason", t.entered AS "Entered", t.held AS "Held", t.entry_price AS "EntryPrice", t.exit_price AS "ExitPrice",
        t.fees AS "Fees", t.funding AS "Funding", t.result AS "Result", t.entry_wait_seconds AS "EntryWaitSeconds", t.stop_attempts AS "StopAttempts",
        t.stop_failures AS "StopFailures", t.unrealised AS "Unrealised", t.marked_at AS "MarkedAt", t.flat_since AS "FlatSince",
        t.created_at AS "CreatedAt", t.opened_at AS "OpenedAt", t.closed_at AS "ClosedAt",
        t.breakeven_trigger AS "BreakevenTrigger", t.profit_levels::text AS "ProfitLevels", t.trailing_trigger AS "TrailingTrigger",
        t.trailing_distance AS "TrailingDistance", t.breakeven_stop AS "BreakevenStop", t.breakeven_at AS "BreakevenAt",
        t.trailing_state AS "TrailingState", t.trailing_refusal AS "TrailingRefusal",
        t.idea_stop AS "IdeaStop", t.loss_limit AS "LossLimit", t.stop_moved AS "StopMoved", t.stop_refusal AS "StopRefusal",
        t.exchange AS "Exchange", t.instrument_uid AS "InstrumentUid", t.lot AS "Lot", t.currency AS "Currency", t.fee_rate AS "FeeRate",
        t.idea_after_seconds AS "IdeaAfterSeconds", t.trading_after AS "TradingAfter", t.limit_base AS "LimitBase", t.added_amount AS "AddedAmount"
        """;

    public const string OrderColumns =
        """
        trade_id AS "TradeId", number AS "Number", purpose AS "Purpose", reason AS "Reason", quantity AS "Quantity", status AS "Status",
        attempts AS "Attempts", next_attempt_at AS "NextAttemptAt", exchange_order_id AS "ExchangeOrderId", refusal AS "Refusal", created_at AS "CreatedAt",
        price AS "Price", level AS "Level", cancel_requested AS "CancelRequested", request_id AS "RequestId", sent_at AS "SentAt", ended_at AS "EndedAt",
        amount AS "Amount", click_price AS "ClickPrice", add_settled AS "AddSettled", filled AS "Filled"
        """;

    public const string FillColumns =
        """
        exec_id AS "ExecId", trade_id AS "TradeId", side AS "Side", price AS "Price", quantity AS "Quantity", fee AS "Fee", kind AS "Kind",
        reason AS "Reason", time AS "Time", fee_state AS "FeeState"
        """;

    public const string InsertTrade =
        """
        INSERT INTO trades (id, idea_id, symbol, side, strategy_id, strategy_name, strategy_version, timeframe, idea_moment, idea_until, until, idea_entry,
                            account_id, account_name, amount, leverage, click_price, quantity, stop, stop_source, target, state, reason,
                            entry_wait_seconds, stop_attempts, created_at, breakeven_trigger, profit_levels, trailing_trigger, trailing_distance,
                            idea_stop, loss_limit, stop_moved, exchange, instrument_uid, lot, currency, fee_rate, idea_after_seconds, trading_after, limit_base, added_amount)
        VALUES (@Id, @IdeaId, @Symbol, @Side, @StrategyId, @Strategy, @Version, @Timeframe, @IdeaMoment, @IdeaUntil, @Until, @IdeaEntry,
                @AccountId, @AccountName, @Amount, @Leverage, @ClickPrice, @Quantity, @Stop, @StopSource, @Target, @State, @Reason,
                @EntryWaitSeconds, @StopAttempts, @CreatedAt, @BreakevenTrigger, @ProfitLevels::jsonb, @TrailingTrigger, @TrailingDistance,
                @IdeaStop, @LossLimit, @StopMoved, @Exchange, @InstrumentUid, @Lot, @Currency, @FeeRate, @IdeaAfterSeconds, @TradingAfter, @LimitBase, @AddedAmount)
        """;

    public const string UpdateTrade =
        """
        UPDATE trades SET until = @Until, amount = @Amount, quantity = @Quantity, state = @State, reason = @Reason, close_reason = @CloseReason,
                          entered = @Entered, held = @Held, entry_price = @EntryPrice,
                          exit_price = @ExitPrice, fees = @Fees, funding = @Funding, result = @Result, stop_failures = @StopFailures,
                          unrealised = @Unrealised, marked_at = @MarkedAt, flat_since = @FlatSince, opened_at = @OpenedAt, closed_at = @ClosedAt,
                          breakeven_stop = @BreakevenStop, breakeven_at = @BreakevenAt, trailing_state = @TrailingState, trailing_refusal = @TrailingRefusal,
                          stop = @Stop, stop_source = @StopSource, loss_limit = @LossLimit, stop_moved = @StopMoved,
                          idea_stop = @IdeaStop, stop_refusal = @StopRefusal, profit_levels = @ProfitLevels::jsonb,
                          trailing_trigger = @TrailingTrigger, trailing_distance = @TrailingDistance, trading_after = @TradingAfter,
                          limit_base = @LimitBase, added_amount = @AddedAmount
        WHERE id = @Id
        """;

    // When the exchange took the order and when it ended are written by the database in the write that changes its state, and
    // the first ones are never written over (change add-trade-events, design.md, decision 1).
    public const string UpsertOrder =
        """
        INSERT INTO trade_orders (trade_id, number, purpose, reason, quantity, status, attempts, next_attempt_at, exchange_order_id, refusal, created_at, price, level,
                                  cancel_requested, request_id, sent_at, ended_at, amount, click_price, add_settled, filled)
        VALUES (@TradeId, @Number, @Purpose, @Reason, @Quantity, @Status, @Attempts, @NextAttemptAt, @ExchangeOrderId, @Refusal, @CreatedAt, @Price, @Level,
                @CancelRequested, @RequestId, CASE WHEN @Status = 'sent' THEN now() END, CASE WHEN @Status IN ('filled', 'rejected', 'cancelled') THEN now() END,
                @Amount, @ClickPrice, @AddSettled, @Filled)
        ON CONFLICT (trade_id, number) DO UPDATE SET reason = EXCLUDED.reason, quantity = EXCLUDED.quantity, status = EXCLUDED.status,
            attempts = EXCLUDED.attempts, next_attempt_at = EXCLUDED.next_attempt_at, exchange_order_id = EXCLUDED.exchange_order_id, refusal = EXCLUDED.refusal,
            level = EXCLUDED.level, cancel_requested = EXCLUDED.cancel_requested, price = EXCLUDED.price,
            request_id = EXCLUDED.request_id, add_settled = EXCLUDED.add_settled, filled = EXCLUDED.filled,
            sent_at = coalesce(trade_orders.sent_at, CASE WHEN EXCLUDED.status = 'sent' THEN now() END),
            ended_at = coalesce(trade_orders.ended_at, CASE WHEN EXCLUDED.status IN ('filled', 'rejected', 'cancelled') THEN now() END)
        """;

    public const string InsertFill =
        """
        INSERT INTO trade_fills (exec_id, trade_id, side, price, quantity, fee, kind, reason, time, fee_state)
        VALUES (@ExecId, @TradeId, @Side, @Price, @Quantity, @Fee, @Kind, @Reason, @Time, @FeeState)
        ON CONFLICT (exec_id) DO NOTHING
        """;

    /// <summary>
    ///     The fee of a fill the broker told after it (change take-moex-idea-trades, design.md, decision 8): the fill keeps
    ///     its row, its fee and its mark change.
    /// </summary>
    public const string UpdateFillFee = "UPDATE trade_fills SET fee = @Fee, fee_state = @FeeState WHERE exec_id = @ExecId";

    public static object Insert(Trade trade)
    {
        return new
        {
            trade.Id,
            trade.IdeaId,
            trade.Symbol,
            Side = TradeNames.Of(trade.Side),
            trade.StrategyId,
            trade.Strategy,
            trade.Version,
            Timeframe = trade.Timeframe is { } timeframe ? Timeframes.Name(timeframe) : null,
            trade.IdeaMoment,
            trade.IdeaUntil,
            trade.Until,
            trade.IdeaEntry,
            trade.AccountId,
            trade.AccountName,
            trade.Amount,
            trade.Leverage,
            trade.ClickPrice,
            trade.Quantity,
            trade.Stop,
            StopSource = TradeNames.Of(trade.StopSource),
            trade.Target,
            State = TradeNames.Of(trade.State),
            trade.Reason,
            EntryWaitSeconds = (int)trade.EntryWait.TotalSeconds,
            trade.StopAttempts,
            trade.CreatedAt,
            trade.Plan.BreakevenTrigger,
            ProfitLevels = ProfitPlanColumns.Levels(trade.Plan),
            trade.Plan.TrailingTrigger,
            trade.Plan.TrailingDistance,
            trade.IdeaStop,
            trade.LossLimit,
            trade.StopMoved,
            Exchange = Exchanges.Name(trade.Exchange),
            trade.InstrumentUid,
            trade.Lot,
            trade.Currency,
            trade.FeeRate,
            IdeaAfterSeconds = trade.IdeaAfter is { } after ? (long?)after.TotalSeconds : null,
            trade.TradingAfter,
            trade.LimitBase,
            trade.AddedAmount
        };
    }

    public static object Update(Trade trade)
    {
        return new
        {
            trade.Id,
            trade.Until,
            trade.Amount,
            trade.Quantity,
            State = TradeNames.Of(trade.State),
            trade.Reason,
            CloseReason = trade.CloseReason is { } reason ? TradeNames.Of(reason) : null,
            trade.Numbers.Entered,
            trade.Numbers.Held,
            trade.Numbers.EntryPrice,
            trade.Numbers.ExitPrice,
            trade.Numbers.Fees,
            trade.Numbers.Funding,
            trade.Result,
            trade.StopFailures,
            trade.Unrealised,
            trade.MarkedAt,
            trade.FlatSince,
            trade.OpenedAt,
            trade.ClosedAt,
            trade.BreakevenStop,
            trade.BreakevenAt,
            TrailingState = TradeNames.Of(trade.Trailing),
            trade.TrailingRefusal,
            trade.Stop,
            StopSource = TradeNames.Of(trade.StopSource),
            trade.LossLimit,
            trade.StopMoved,
            trade.IdeaStop,
            trade.StopRefusal,
            ProfitLevels = ProfitPlanColumns.Levels(trade.Plan),
            trade.Plan.TrailingTrigger,
            trade.Plan.TrailingDistance,
            trade.TradingAfter,
            trade.LimitBase,
            trade.AddedAmount
        };
    }

    public static object Of(TradeOrder order)
    {
        return new
        {
            order.TradeId,
            order.Number,
            Purpose = TradeNames.Of(order.Purpose),
            Reason = order.Reason is { } reason ? TradeNames.Of(reason) : null,
            order.Quantity,
            Status = TradeNames.Of(order.Status),
            order.Attempts,
            order.NextAttemptAt,
            order.ExchangeOrderId,
            order.Refusal,
            order.CreatedAt,
            order.Price,
            order.Level,
            order.CancelRequested,
            order.RequestId,
            order.Amount,
            order.ClickPrice,
            order.AddSettled,
            order.Filled
        };
    }

    public static object Of(TradeFill fill)
    {
        return new
        {
            fill.ExecId,
            fill.TradeId,
            Side = TradeNames.Of(fill.Side),
            fill.Price,
            fill.Quantity,
            fill.Fee,
            Kind = TradeNames.Of(fill.Kind),
            Reason = fill.Reason is { } reason ? TradeNames.Of(reason) : null,
            fill.Time,
            FeeState = FeeName(fill.FeeState)
        };
    }

    public static string? FeeName(FillFeeState state)
    {
        return state switch
        {
            FillFeeState.Estimated => "estimated",
            FillFeeState.Unconfirmed => "unconfirmed",
            _ => null
        };
    }

    public static FillFeeState FeeState(string? name)
    {
        return name switch
        {
            "estimated" => FillFeeState.Estimated,
            "unconfirmed" => FillFeeState.Unconfirmed,
            _ => FillFeeState.Fact
        };
    }

    internal sealed class TradeRow
    {
        public Guid Id { get; init; }

        // The fields of the idea and the end are null for a trade by hand (change add-manual-trades, design.md, decision 1).
        public Guid? IdeaId { get; init; }

        public string Symbol { get; init; } = "";

        public string Side { get; init; } = "";

        public Guid? StrategyId { get; init; }

        public string? Strategy { get; init; }

        public int? Version { get; init; }

        public string? Timeframe { get; init; }

        public DateTimeOffset? IdeaMoment { get; init; }

        public DateTimeOffset? IdeaUntil { get; init; }

        public DateTimeOffset? Until { get; init; }

        public decimal? IdeaEntry { get; init; }

        public Guid? AccountId { get; init; }

        public string AccountName { get; init; } = "";

        public decimal Amount { get; init; }

        public int Leverage { get; init; }

        public decimal ClickPrice { get; init; }

        public decimal Quantity { get; init; }

        public decimal Stop { get; init; }

        public string StopSource { get; init; } = "";

        public decimal? Target { get; init; }

        public string State { get; init; } = "";

        public string? Reason { get; init; }

        public string? CloseReason { get; init; }

        public decimal Entered { get; init; }

        public decimal Held { get; init; }

        public decimal? EntryPrice { get; init; }

        public decimal? ExitPrice { get; init; }

        public decimal Fees { get; init; }

        public decimal Funding { get; init; }

        public decimal? Result { get; init; }

        public int EntryWaitSeconds { get; init; }

        public int StopAttempts { get; init; }

        public int StopFailures { get; init; }

        public decimal? Unrealised { get; init; }

        public DateTimeOffset? MarkedAt { get; init; }

        public DateTimeOffset? FlatSince { get; init; }

        public DateTimeOffset CreatedAt { get; init; }

        public DateTimeOffset? OpenedAt { get; init; }

        public DateTimeOffset? ClosedAt { get; init; }

        public double? IdeaResult { get; init; }

        public string? Company { get; init; }

        public bool FeeEstimated { get; init; }

        public bool FeeUnconfirmed { get; init; }

        public decimal? BreakevenTrigger { get; init; }

        public string? ProfitLevels { get; init; }

        public decimal? TrailingTrigger { get; init; }

        public decimal? TrailingDistance { get; init; }

        public decimal? BreakevenStop { get; init; }

        public DateTimeOffset? BreakevenAt { get; init; }

        public string? TrailingState { get; init; }

        public string? TrailingRefusal { get; init; }

        public decimal? IdeaStop { get; init; }

        public decimal? LossLimit { get; init; }

        public bool StopMoved { get; init; }

        public string? StopRefusal { get; init; }

        public string Exchange { get; init; } = "bybit";

        public string? InstrumentUid { get; init; }

        public decimal Lot { get; init; } = 1m;

        public string Currency { get; init; } = Trade.Usdt;

        public decimal? FeeRate { get; init; }

        public long? IdeaAfterSeconds { get; init; }

        public TimeSpan? TradingAfter { get; init; }

        public decimal LimitBase { get; init; }

        public decimal AddedAmount { get; init; }

        public Trade ToDomain()
        {
            var trade = new Trade
            {
                Id = Id,
                IdeaId = IdeaId,
                Symbol = Symbol,
                Side = TradeNames.Side(Side),
                StrategyId = StrategyId,
                Strategy = Strategy,
                Version = Version,
                Timeframe = Timeframe is null ? null : Timeframes.TryParse(Timeframe, out TimeSpan timeframe) ? timeframe : throw new InvalidOperationException($"{Timeframe} is not a timeframe."),
                IdeaMoment = IdeaMoment,
                IdeaUntil = IdeaUntil,
                Until = Until,
                IdeaEntry = IdeaEntry,
                AccountId = AccountId,
                AccountName = AccountName,
                Amount = Amount,
                Leverage = Leverage,
                ClickPrice = ClickPrice,
                Quantity = Quantity,
                Stop = Stop,
                StopSource = TradeNames.Source(StopSource),
                Target = Target,
                EntryWait = TimeSpan.FromSeconds(EntryWaitSeconds),
                StopAttempts = StopAttempts,
                StopFailures = StopFailures,
                Unrealised = Unrealised,
                MarkedAt = MarkedAt,
                FlatSince = FlatSince,
                CreatedAt = CreatedAt,
                Plan = ProfitPlanColumns.Of(BreakevenTrigger, ProfitLevels, TrailingTrigger, TrailingDistance),
                BreakevenStop = BreakevenStop,
                BreakevenAt = BreakevenAt,
                Trailing = TradeNames.Trailing(TrailingState),
                TrailingRefusal = TrailingRefusal,
                IdeaStop = IdeaStop,
                LossLimit = LossLimit,
                StopMoved = StopMoved,
                StopRefusal = StopRefusal,
                Exchange = Exchanges.TryParse(Exchange, out Exchange exchange) ? exchange : throw new InvalidOperationException($"{Exchange} is not an exchange."),
                InstrumentUid = InstrumentUid,
                Lot = Lot,
                Currency = Currency,
                FeeRate = FeeRate,
                IdeaAfter = IdeaAfterSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
                TradingAfter = TradingAfter,
                LimitBase = LimitBase,
                AddedAmount = AddedAmount
            };
            var numbers = new TradeResult(Entered, Held, EntryPrice, ExitPrice, Fees, Funding, Result ?? 0m, false, null);
            return trade.Restore(TradeNames.State(State), Reason, TradeNames.Reason(CloseReason), numbers, Result, OpenedAt, ClosedAt);
        }
    }

    internal sealed class OrderRow
    {
        public Guid TradeId { get; init; }

        public int Number { get; init; }

        public string Purpose { get; init; } = "";

        public string? Reason { get; init; }

        public decimal Quantity { get; init; }

        public string Status { get; init; } = "";

        public int Attempts { get; init; }

        public DateTimeOffset NextAttemptAt { get; init; }

        public string? ExchangeOrderId { get; init; }

        public string? Refusal { get; init; }

        public DateTimeOffset CreatedAt { get; init; }

        public decimal? Price { get; init; }

        public int? Level { get; init; }

        public bool CancelRequested { get; init; }

        public Guid? RequestId { get; init; }

        public DateTimeOffset? SentAt { get; init; }

        public DateTimeOffset? EndedAt { get; init; }

        public decimal? Amount { get; init; }

        public decimal? ClickPrice { get; init; }

        public bool AddSettled { get; init; } = true;

        public decimal? Filled { get; init; }

        public TradeOrder ToDomain()
        {
            return new TradeOrder(TradeId, Number, TradeNames.Purpose(Purpose), TradeNames.Reason(Reason), Quantity, TradeNames.Status(Status), Attempts, NextAttemptAt, ExchangeOrderId, Refusal, CreatedAt, Price, Level, CancelRequested, RequestId, SentAt, EndedAt, Amount, ClickPrice, AddSettled, Filled);
        }
    }

    internal sealed class FillRow
    {
        public string ExecId { get; init; } = "";

        public Guid TradeId { get; init; }

        public string Side { get; init; } = "";

        public decimal Price { get; init; }

        public decimal Quantity { get; init; }

        public decimal Fee { get; init; }

        public string Kind { get; init; } = "";

        public string? Reason { get; init; }

        public DateTimeOffset Time { get; init; }

        public string? FeeState { get; init; }

        public TradeFill ToDomain()
        {
            return new TradeFill(ExecId, TradeId, TradeNames.Side(Side), Price, Quantity, Fee, TradeNames.Kind(Kind), TradeNames.Reason(Reason), Time, TradeRows.FeeState(FeeState));
        }
    }
}
