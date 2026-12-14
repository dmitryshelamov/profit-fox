using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

/// <summary>
///     Trades for the tests (change take-idea-trades): a long on <c>SOLUSDT</c> of 100 USDT at 3× entered at 237.40, 0.4 of
///     it, with the stop of the idea at 231.38 and the target at 245.54, waiting for its entry, unless the test gives what it
///     checks. The end of the idea is the end of the trade unless the test moved it. The stop of the idea and the limit of the
///     loss the stop was counted by (change apply-loss-limit-to-open-trades) are unknown unless the test gives them.
/// </summary>
public static class TradeGenerator
{
    public static readonly DateTimeOffset Click = new DateTimeOffset(2026, 11, 28, 14, 0, 0, TimeSpan.Zero);

    public static Trade Long(
        Guid? account = null,
        string accountName = "Основной",
        string symbol = "SOLUSDT",
        TradeSide side = TradeSide.Long,
        decimal amount = 100m,
        decimal quantity = 0.4m,
        decimal stop = 231.38m,
        decimal? target = 245.54m,
        DateTimeOffset? until = null,
        DateTimeOffset? created = null,
        Guid? idea = null,
        int stopAttempts = 3,
        TimeSpan? entryWait = null,
        ProfitPlan? plan = null,
        DateTimeOffset? ideaUntil = null,
        decimal clickPrice = 237.40m,
        int leverage = 3,
        StopSource stopSource = StopSource.Idea,
        decimal? ideaStop = null,
        decimal? lossLimit = null)
    {
        DateTimeOffset at = created ?? Click;
        return new Trade
        {
            Id = Guid.NewGuid(),
            IdeaId = idea ?? Guid.NewGuid(),
            Symbol = symbol,
            Side = side,
            StrategyId = Guid.NewGuid(),
            Strategy = "breakout-long",
            Version = 7,
            Timeframe = TimeSpan.FromHours(1),
            IdeaMoment = at.AddHours(-1),
            IdeaUntil = ideaUntil ?? until ?? at.AddHours(3),
            Until = until ?? at.AddHours(3),
            IdeaEntry = 236.10m,
            AccountId = account ?? Guid.NewGuid(),
            AccountName = accountName,
            Amount = amount,
            Leverage = leverage,
            ClickPrice = clickPrice,
            Quantity = quantity,
            Stop = stop,
            StopSource = stopSource,
            IdeaStop = ideaStop,
            LossLimit = lossLimit,
            Target = target,
            EntryWait = entryWait ?? TimeSpan.FromSeconds(30),
            StopAttempts = stopAttempts,
            Plan = plan ?? ProfitPlan.None,
            CreatedAt = at
        };
    }

    /// <summary>
    ///     A trade by hand without an idea (change add-manual-trades): a long on <c>SOLUSDT</c> of 100 USDT at 3× clicked at
    ///     238.42, 0.4 of it, with no stop typed — the stop at the limit of 3 %, 231.27 —, no target and no end, waiting for its
    ///     entry, unless the test gives what it checks.
    /// </summary>
    public static Trade Manual(
        Guid? account = null,
        string accountName = "Основной",
        string symbol = "SOLUSDT",
        TradeSide side = TradeSide.Long,
        decimal amount = 100m,
        decimal quantity = 0.4m,
        decimal clickPrice = 238.42m,
        decimal stop = 231.27m,
        StopSource stopSource = StopSource.Limit,
        decimal? typedStop = null,
        decimal? lossLimit = 3m,
        decimal? target = null,
        DateTimeOffset? until = null,
        DateTimeOffset? created = null,
        int leverage = 3,
        ProfitPlan? plan = null)
    {
        DateTimeOffset at = Microseconds(created ?? Click);
        return new Trade
        {
            Id = Guid.NewGuid(),
            Symbol = symbol,
            Side = side,
            Until = until is { } end ? Microseconds(end) : null,
            AccountId = account ?? Guid.NewGuid(),
            AccountName = accountName,
            Amount = amount,
            Leverage = leverage,
            ClickPrice = clickPrice,
            Quantity = quantity,
            Stop = stop,
            StopSource = stopSource,
            IdeaStop = typedStop,
            LossLimit = lossLimit,
            Target = target,
            EntryWait = TimeSpan.FromSeconds(30),
            StopAttempts = 3,
            Plan = plan ?? ProfitPlan.None,
            CreatedAt = at
        };
    }

    /// <summary>
    ///     A trade on a share at T-Invest (change take-moex-idea-trades): 3 lots of 10 shares of <c>SBER</c> at 306.70 ₽, the
    ///     idea 4 hours of trading time, the fee of the broker 0.05 % per side.
    /// </summary>
    public static Trade Share(
        Guid? account = null,
        string accountName = "Акции",
        string symbol = "SBER",
        TradeSide side = TradeSide.Long,
        decimal lots = 3m,
        decimal lot = 10m,
        decimal price = 306.70m,
        decimal stop = 298.00m,
        decimal? target = 318.00m,
        DateTimeOffset? created = null,
        DateTimeOffset? until = null,
        TimeSpan? after = null,
        Guid? idea = null,
        int stopAttempts = 3,
        TimeSpan? entryWait = null,
        decimal feeRate = 0.0005m,
        string uid = "e6123145-9665-43e0-8413-cd61b8aa9b13")
    {
        // Postgres keeps microseconds: a time with finer ticks would not read back equal.
        DateTimeOffset at = Microseconds(created ?? Click);
        until = until is { } end ? Microseconds(end) : null;
        decimal quantity = lots * lot;
        return new Trade
        {
            Id = Guid.NewGuid(),
            IdeaId = idea ?? Guid.NewGuid(),
            Symbol = symbol,
            Exchange = Exchange.TInvest,
            InstrumentUid = uid,
            Lot = lot,
            Currency = Trade.Rub,
            FeeRate = feeRate,
            IdeaAfter = after ?? TimeSpan.FromHours(4),
            Side = side,
            StrategyId = Guid.NewGuid(),
            Strategy = "breakout-long",
            Version = 7,
            Timeframe = TimeSpan.FromHours(1),
            IdeaMoment = at.AddMinutes(-10),
            IdeaUntil = until ?? at.AddHours(4),
            Until = until ?? at.AddHours(4),
            IdeaEntry = price,
            AccountId = account ?? Guid.NewGuid(),
            AccountName = accountName,
            Amount = quantity * price,
            Leverage = 1,
            ClickPrice = price,
            Quantity = quantity,
            Stop = stop,
            StopSource = StopSource.Idea,
            Target = target,
            EntryWait = entryWait ?? TimeSpan.FromSeconds(30),
            StopAttempts = stopAttempts,
            CreatedAt = at
        };
    }

    public static Trade Of(Idea idea, Guid account, string accountName = "Основной", decimal quantity = 0.4m, decimal stop = 231.38m, decimal? target = 245.54m, DateTimeOffset? created = null)
    {
        DateTimeOffset at = created ?? DateTimeOffset.UtcNow;
        return new Trade
        {
            Id = Guid.NewGuid(),
            IdeaId = idea.Id,
            Symbol = idea.Symbol,
            Side = idea.Side == EntrySide.Long ? TradeSide.Long : TradeSide.Short,
            StrategyId = idea.StrategyId,
            Strategy = idea.StrategyName,
            Version = idea.StrategyVersion,
            Timeframe = idea.Timeframe,
            IdeaMoment = idea.Moment,
            IdeaUntil = idea.Until!.Value,
            Until = idea.Until!.Value,
            IdeaEntry = (decimal)idea.ShownEntry,
            AccountId = account,
            AccountName = accountName,
            Amount = 100m,
            Leverage = 3,
            ClickPrice = 237.40m,
            Quantity = quantity,
            Stop = stop,
            StopSource = StopSource.Idea,
            Target = target,
            EntryWait = TimeSpan.FromSeconds(30),
            StopAttempts = 3,
            CreatedAt = at.AddTicks(-(at.Ticks % TimeSpan.TicksPerMicrosecond))
        };
    }

    private static DateTimeOffset Microseconds(DateTimeOffset at)
    {
        return at.AddTicks(-(at.Ticks % TimeSpan.TicksPerMicrosecond));
    }

    public static TradeOrder Order(Trade trade, int number, TradeOrderPurpose purpose, TradeCloseReason? reason = null, TradeOrderStatus status = TradeOrderStatus.Pending)
    {
        return new TradeOrder(trade.Id, number, purpose, reason, trade.Quantity, status, 0, trade.CreatedAt, null, null, trade.CreatedAt);
    }

    /// <summary>
    ///     The order of the level <paramref name="level" /> of the plan (change add-profit-protection): a limit order of the
    ///     quantity at the price.
    /// </summary>
    public static TradeOrder Milestone(Trade trade, int number, int level, decimal price, decimal quantity, TradeOrderStatus status = TradeOrderStatus.Sent, string? refusal = null)
    {
        return new TradeOrder(trade.Id, number, TradeOrderPurpose.Milestone, TradeCloseReason.Milestone, quantity, status, 0, trade.CreatedAt, null, refusal, trade.CreatedAt, price, level);
    }

    /// <summary>
    ///     An add to the position of the trade (change add-to-trade): a market order of the side of the trade of the quantity,
    ///     with the sum the owner gave and the price at his click.
    /// </summary>
    public static TradeOrder Add(Trade trade, int number, decimal amount, decimal clickPrice, decimal quantity, TradeOrderStatus status = TradeOrderStatus.Pending, bool settled = true)
    {
        return new TradeOrder(trade.Id, number, TradeOrderPurpose.Add, null, quantity, status, 0, trade.CreatedAt, null, null, trade.CreatedAt, Amount: amount, ClickPrice: clickPrice, AddSettled: settled);
    }

    /// <summary>
    ///     A long on <c>BTCUSDT</c> of 100 USDT at 3× clicked at 100000, 0.001 of it, the stop 97000 by the limit of 3 % and no
    ///     target, open by one fill of its entry at the price of the click (change add-to-trade), unless the test gives others.
    /// </summary>
    public static Trade OpenBtc(
        TradeSide side = TradeSide.Long,
        decimal amount = 100m,
        decimal quantity = 0.001m,
        decimal clickPrice = 100000m,
        decimal? stop = null,
        StopSource stopSource = StopSource.Limit,
        decimal? ideaStop = null,
        decimal? lossLimit = 3m,
        decimal? target = null,
        bool manual = false,
        DateTimeOffset? until = null,
        ProfitPlan? plan = null)
    {
        decimal protective = stop ?? clickPrice * (1 - (int)side * 0.03m);
        Trade trade = manual
            ? Manual(symbol: "BTCUSDT", side: side, amount: amount, quantity: quantity, clickPrice: clickPrice, stop: protective, stopSource: stopSource, typedStop: ideaStop, lossLimit: lossLimit, target: target, until: until, plan: plan)
            : Long(symbol: "BTCUSDT", side: side, amount: amount, quantity: quantity, clickPrice: clickPrice, stop: protective, stopSource: stopSource, ideaStop: ideaStop, lossLimit: lossLimit, target: target, until: until, plan: plan);
        trade.Apply([new TradeFill("e1", trade.Id, side, clickPrice, quantity, 0m, FillKind.Entry, null, trade.CreatedAt.AddSeconds(1))]);
        return trade;
    }
}
