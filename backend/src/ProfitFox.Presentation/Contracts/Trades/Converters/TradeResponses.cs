using ProfitFox.Application.Contracts.Trades;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Presentation.Contracts.Trades.Converters;

/// <summary>
///     The trades, the count of an entry and the risk module as the API sends them.
/// </summary>
public static class TradeResponses
{
    public static TradeResponse Of(Trade trade, double? ideaResult = null, IReadOnlyList<TradeOrder>? milestones = null, decimal? limitStop = null, decimal? breakevenPrice = null, IReadOnlyList<TradeOrder>? adds = null)
    {
        return new TradeResponse(
            trade.Id,
            trade.IdeaId,
            trade.Symbol,
            TradeNames.Of(trade.Side),
            trade.Strategy,
            trade.Version,
            trade.Timeframe is { } timeframe ? Timeframes.Name(timeframe) : null,
            trade.IdeaMoment?.ToUnixTimeMilliseconds(),
            trade.Until?.ToUnixTimeMilliseconds(),
            trade.IdeaUntil?.ToUnixTimeMilliseconds(),
            trade.IdeaEntry,
            trade.AccountId,
            trade.AccountName,
            trade.Amount,
            trade.Leverage,
            trade.ClickPrice,
            trade.Quantity,
            trade.Numbers.Held,
            trade.Stop,
            TradeNames.Of(trade.StopSource),
            trade.Target,
            TradeNames.Of(trade.State),
            trade.Reason,
            trade.CloseReason is { } reason ? TradeNames.Of(reason) : null,
            trade.Numbers.EntryPrice,
            trade.Numbers.ExitPrice,
            trade.Numbers.Fees,
            trade.Numbers.Funding,
            trade.Result,
            trade.Result is { } result && trade.TotalAmount > 0 ? result / trade.TotalAmount : null,
            trade.Unrealised,
            trade.MarkedAt?.ToUnixTimeMilliseconds(),
            trade.CreatedAt.ToUnixTimeMilliseconds(),
            trade.OpenedAt?.ToUnixTimeMilliseconds(),
            trade.ClosedAt?.ToUnixTimeMilliseconds(),
            ideaResult,
            trade.ActiveStop,
            // «в ноль»: the breakeven taken and in force — a stop of the trade nearer than it is the one that acts (change
            // edit-trade-stop-and-plan, design.md, decision 11).
            trade.BreakevenAt is not null && !trade.StopInForce,
            [.. Levels(trade, milestones ?? [])],
            TradeNames.Of(trade.Trailing),
            trade.TrailingRefusal,
            trade.Numbers.Entered > 0 ? trade.Numbers.Held / trade.Numbers.Entered : null,
            trade.IdeaStop,
            trade.StopMoved,
            trade.StopRefusal,
            limitStop,
            trade.Plan.BreakevenTrigger,
            trade.Plan.Trailing ? trade.Plan.TrailingTrigger : null,
            trade.Plan.Trailing ? trade.Plan.TrailingDistance : null,
            breakevenPrice ?? trade.BreakevenStop,
            trade.TotalAmount,
            [.. (adds ?? []).Where(order => order.Purpose == TradeOrderPurpose.Add).OrderBy(order => order.Number).Select(Of)])
        {
            Manual = trade.Manual
        };
    }

    /// <summary>
    ///     A row of the list or the window of a trade with what a trade on a share adds (change take-moex-idea-trades,
    ///     design.md, decision 12): the exchange, the currency, the lot, the company, the marks of the fee, the trading time
    ///     left, the wait of a close outside the main session and the stop orders at the broker.
    /// </summary>
    public static TradeResponse Of(TradeListItem item, decimal? limitStop = null, decimal? breakevenPrice = null)
    {
        Trade trade = item.Trade;
        TradeResponse response = Of(trade, item.IdeaResult, item.Milestones, limitStop, breakevenPrice, item.Adds);
        if (!trade.OnShare)
        {
            return response;
        }

        return response with
        {
            Exchange = Exchanges.Name(trade.Exchange),
            Currency = trade.Currency,
            Lot = trade.Lot,
            Company = item.Company,
            FeeEstimated = item.FeeEstimated,
            FeeUnconfirmed = item.FeeUnconfirmed,
            TradingLeft = item.TradingLeft is { } left ? (long)left.TotalMilliseconds : null,
            IdeaAfter = trade.IdeaAfter is { } idea ? (long)idea.TotalMinutes : null,
            TradingAfter = trade.TradingAfter is { } own ? (long)own.TotalMinutes : null,
            SessionMinutes = item.Session is { } session ? (long)session.TotalMinutes : null,
            Waiting = item.Close is { Refusal: { } wait } ? wait : null,
            WaitingUntil = item.Close?.NextAttemptAt.ToUnixTimeMilliseconds(),
            StopOrders = [.. item.StopOrders.Select(order => new TradeStopOrderResponse(order.Purpose == TradeOrderPurpose.Stop ? "stop" : "target", order.Price, order.Quantity, TradeNames.Of(order.Status), order.Refusal))]
        };
    }

    // An add to the position (change add-to-trade, design.md, decision 9): its price is the mean price of its fills.
    private static TradeAddResponse Of(TradeOrder add)
    {
        return new TradeAddResponse(add.CreatedAt.ToUnixTimeMilliseconds(), add.Amount ?? 0m, add.Quantity, add.Filled > 0 ? add.Price : null, TradeNames.Of(add.Status), add.Refusal);
    }

    /// <summary>
    ///     The count of an add to an open trade (change add-to-trade, design.md, decision 9).
    /// </summary>
    public static AddPreviewResponse Of(AddPreviewInternal preview)
    {
        AddCalculation count = preview.Calculation;
        return new AddPreviewResponse(
            TradeNames.Of(count.Side),
            count.Price,
            count.Amount,
            count.Leverage,
            count.Quantity,
            count.Value,
            count.Margin,
            count.AmountBefore,
            count.AmountAfter,
            count.HeldBefore,
            count.HeldAfter,
            count.AverageBefore,
            count.AverageAfter,
            count.StopBefore,
            TradeNames.Of(count.StopSourceBefore),
            count.StopAfter,
            TradeNames.Of(count.StopSourceAfter),
            count.LossLimit,
            count.LossAtStopGross,
            count.LossAtStop,
            count.Target,
            count.ProfitAtTarget,
            count.Liquidation,
            count.Needed,
            count.AmountLeft,
            [.. count.Levels.Select(level => new AddLevelResponse(level.Level, level.Trigger, level.PriceBefore, level.QuantityBefore, level.PriceAfter, level.QuantityAfter))],
            preview.Free,
            [.. count.Checks.Select(Of)],
            count.Passed);
    }

    // The orders of the levels of the plan as it is: the ones the owner took out of it are not told (change
    // edit-trade-stop-and-plan, design.md, decision 10), each with the trigger and the share of its level.
    private static IEnumerable<TradeLevelResponse> Levels(Trade trade, IReadOnlyList<TradeOrder> milestones)
    {
        IReadOnlyList<ProfitLevel> plan = trade.Plan.Levels;
        return milestones
            .Where(order => order is { Purpose: TradeOrderPurpose.Milestone, CancelRequested: false })
            .OrderBy(order => order.Level)
            .Select(order =>
            {
                ProfitLevel? level = order.Level is { } number && number >= 1 && number <= plan.Count ? plan[number - 1] : null;
                return new TradeLevelResponse(order.Level ?? 0, order.Price, order.Quantity, TradeNames.Of(order.Status), order.Refusal, level?.Trigger, level?.Share);
            });
    }

    /// <summary>
    ///     The feed of events of a trade (change add-trade-events, design.md, decision 3).
    /// </summary>
    public static TradeEventsResponse Of(TradeEventFeed feed)
    {
        return new TradeEventsResponse([.. feed.Events.Select(Of)], feed.Fees, feed.Funding);
    }

    private static TradeEventResponse Of(TradeEvent row)
    {
        return new TradeEventResponse(
            row.At.ToUnixTimeMilliseconds(),
            Kind(row.Kind),
            row.Amount,
            row.Leverage,
            row.Price,
            row.Order is { } order
                ? new TradeEventOrderResponse(
                    order.Number,
                    TradeNames.Of(order.Purpose),
                    order.Reason is { } reason ? TradeNames.Of(reason) : null,
                    order.Level,
                    order.Quantity,
                    order.Price,
                    TradeNames.Of(order.Status),
                    order.Attempts,
                    order.Refusal)
                : null,
            row.Fill is { } fill && row.Kind == TradeEventKind.Fill
                ? new TradeEventFillResponse(
                    TradeNames.Of(fill.Side),
                    TradeNames.Of(fill.Kind),
                    fill.Reason is { } exit ? TradeNames.Of(exit) : null,
                    fill.Price,
                    fill.Quantity,
                    fill.Fee,
                    row.Snapshot)
                : null,
            row.Funding,
            row.CloseReason is { } close ? TradeNames.Of(close) : row.Reason);
    }

    private static string Kind(TradeEventKind kind)
    {
        return kind switch
        {
            TradeEventKind.Click => "click",
            TradeEventKind.OrderWritten => "order-written",
            TradeEventKind.OrderAccepted => "order-accepted",
            TradeEventKind.OrderRejected => "order-rejected",
            TradeEventKind.OrderCancelled => "order-cancelled",
            TradeEventKind.OrderState => "order-state",
            TradeEventKind.Fill => "fill",
            TradeEventKind.Funding => "funding",
            TradeEventKind.Closed => "closed",
            _ => "cancelled"
        };
    }

    public static EntryProfitPlanResponse Of(EntryProfitPlan profit)
    {
        string state = profit.State switch
        {
            EntryProfitState.Off => "off",
            EntryProfitState.Empty => "empty",
            _ => "planned"
        };
        if (profit.State != EntryProfitState.Planned)
        {
            return new EntryProfitPlanResponse(state, null, null, null, [], null, null, null, null);
        }

        ProfitPlan plan = profit.Plan;
        ProfitPlanPricing? prices = profit.Prices;
        IReadOnlyList<ProfitLevelPriceResponse> levels = prices is null
            ? [.. plan.Levels.Select((level, index) => new ProfitLevelPriceResponse(index + 1, level.Trigger, level.Share, null, null, null))]
            : [.. prices.Levels.Select(level => new ProfitLevelPriceResponse(level.Number, level.Trigger, level.Share, level.Price, level.Quantity, level.Skip))];
        return new EntryProfitPlanResponse(
            state,
            plan.BreakevenTrigger,
            prices?.BreakevenTrigger,
            prices?.Breakeven,
            levels,
            plan.Trailing ? plan.TrailingTrigger : null,
            plan.Trailing ? plan.TrailingDistance : null,
            prices?.TrailingActive,
            prices?.TrailingDistance);
    }

    public static EntryPreviewResponse Of(EntryPreviewInternal preview)
    {
        EntryCalculation count = preview.Calculation;
        return new EntryPreviewResponse(
            TradeNames.Of(count.Side),
            count.Price,
            count.Amount,
            count.Leverage,
            count.Quantity,
            count.Value,
            count.Margin,
            count.IdeaEntry,
            count.IdeaStop,
            count.IdeaTarget,
            count.Stop,
            count.StopSource is { } source ? TradeNames.Of(source) : null,
            count.LimitStop,
            count.StopDistance,
            count.Target,
            count.TargetDistance,
            count.LossAtStop,
            count.ProfitAtTarget,
            count.Liquidation,
            count.Needed,
            count.Until?.ToUnixTimeMilliseconds(),
            preview.AccountId,
            preview.AccountName,
            preview.Free,
            [.. count.Checks.Select(Of)],
            count.Passed,
            Of(count.Profit))
        {
            Exchange = count.Lots is null ? "bybit" : "tinvest",
            Currency = count.Currency,
            Lots = count.Lots,
            Lot = count.Lot,
            Company = preview.Company,
            TradingLeft = count.TradingLeft is { } left ? (long)left.TotalMilliseconds : null,
            UntilKnown = count.UntilKnown,
            Opens = count.Opens?.ToUnixTimeMilliseconds()
        };
    }

    public static LossLimitPreviewResponse Of(LossLimitPreviewRow row)
    {
        return new LossLimitPreviewResponse(row.TradeId, row.Symbol, TradeNames.Of(row.Side), row.Stop, row.NewStop, TradeNames.Of(row.NewSource), row.Closes, row.LossPercent, row.PriceKnown);
    }

    public static EntryCheckResponse Of(EntryCheck check)
    {
        return new EntryCheckResponse(check.Code, check.Passed, check.Text);
    }

    public static TradeSettingsResponse Of(TradeSettings settings)
    {
        return new TradeSettingsResponse(
            settings.DefaultAccountId,
            settings.DefaultAmount,
            settings.Leverage,
            settings.MaxAmount,
            settings.MaxOpenTrades,
            settings.MaxTotalAmount,
            settings.MaxLossPercent,
            settings.MaxDayLoss,
            (int)settings.ExpiryMargin.TotalMinutes,
            (int)settings.EntryWait.TotalSeconds,
            settings.StopAttempts,
            settings.SavedAt?.ToUnixTimeMilliseconds(),
            settings.ProfitProtection,
            settings.Profit.BreakevenTrigger,
            settings.Profit.Levels.Count == 0 ? null : [.. settings.Profit.Levels.Select(level => new ProfitLevelResponse(level.Trigger, level.Share))],
            settings.Profit.TrailingTrigger,
            settings.Profit.TrailingDistance,
            settings.FeePercent);
    }

    public static TradeSettings Of(TradeSettingsRequest request)
    {
        return new TradeSettings
        {
            DefaultAccountId = request.DefaultAccountId,
            DefaultAmount = request.DefaultAmount,
            Leverage = request.Leverage,
            MaxAmount = request.MaxAmount,
            MaxOpenTrades = request.MaxOpenTrades,
            MaxTotalAmount = request.MaxTotalAmount,
            MaxLossPercent = request.MaxLossPercent,
            MaxDayLoss = request.MaxDayLoss,
            ExpiryMargin = request.ExpiryMarginMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : TradeSettings.DefaultExpiryMargin,
            EntryWait = request.EntryWaitSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : TradeSettings.DefaultEntryWait,
            StopAttempts = request.StopAttempts ?? TradeSettings.DefaultStopAttempts,
            FeePercent = request.FeePercent,
            ProfitProtection = request.ProfitProtection ?? false,
            Profit = new ProfitPlan
            {
                BreakevenTrigger = request.BreakevenTrigger,
                Levels = [.. (request.ProfitLevels ?? []).Select(level => new ProfitLevel(level.Trigger, level.Share))],
                TrailingTrigger = request.TrailingTrigger,
                TrailingDistance = request.TrailingDistance
            }
        };
    }

    public static HaltResponse Of(TradeHalt halt, IReadOnlyList<string> notClosed)
    {
        return new HaltResponse(halt.HaltedAt?.ToUnixTimeMilliseconds(), halt.Loss, halt.Limit, notClosed, halt.LiftedAt?.ToUnixTimeMilliseconds());
    }

    public static RiskStateResponse Of(RiskStateInternal state)
    {
        return new RiskStateResponse(
            state.Missing.Count == 0,
            state.Missing,
            decimal.Round(state.Day.Loss, 2),
            decimal.Round(state.Day.Sum, 2),
            state.Settings.MaxDayLoss,
            state.Day.From.ToUnixTimeMilliseconds(),
            state.OpenTrades,
            state.Settings.MaxOpenTrades,
            state.OpenAmount,
            state.Settings.MaxTotalAmount,
            Of(state.Halt, state.NotClosed),
            state.TraderAlive,
            state.Trader,
            state.Accounts,
            state.Streamed,
            [.. state.Polled.Select(account => new PolledAccountResponse(account.Id, account.Name, account.Since.ToUnixTimeMilliseconds()))],
            state.BybitAccounts,
            Exchanges.Name(state.Exchange),
            state.Exchange == Exchange.TInvest ? "RUB" : "USDT",
            state.ExchangeAccounts,
            state.TradingEnabled,
            state.ShortsEnabled,
            state.SessionOpen,
            state.Opens?.ToUnixTimeMilliseconds());
    }
}
