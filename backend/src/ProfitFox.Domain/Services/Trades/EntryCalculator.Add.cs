using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Domain.Services.Trades;

public static partial class EntryCalculator
{
    /// <summary>
    ///     The count of an add to the position of a trade and its checks (change add-to-trade, design.md, decision 2; spec
    ///     idea-trades «Расчёт добавки», «Проверки добавки»; spec trade-risk «Предел суммы на сделку», «Предел общей суммы»,
    ///     «Свободные деньги»): the quantity is the sum over the price now down to the step of the pair; the mean price after is
    ///     that of what is held and the add; the stop after is that of <see cref="Trade.AfterAdd" />; the loss and the profit
    ///     are for the whole position at the taker fee on both sides. Every check is told, passed or not.
    /// </summary>
    public static AddCalculation CountAdd(AddInput input)
    {
        Trade trade = input.Trade;
        TradeSettings settings = input.Settings;
        TradeSide side = trade.Side;
        int sign = (int)side;
        decimal price = input.Price;
        bool priced = price > 0;
        int leverage = trade.Leverage;
        decimal fee = (decimal)TradeCosts.Default.TakerFee;
        PairRules? rules = input.Rules;
        decimal tick = rules?.TickSize ?? 0m;
        decimal step = rules?.QuantityStep ?? 0m;

        decimal quantity = priced ? input.Amount / price : 0m;
        quantity = step > 0 ? decimal.Floor(quantity / step) * step : quantity;
        decimal value = quantity * price;
        decimal margin = value / leverage;
        decimal needed = input.Amount / leverage + 2 * value * fee;

        decimal held = trade.Numbers.Held;
        decimal? before = trade.Numbers.EntryPrice;
        decimal heldAfter = held + quantity;
        decimal? after = heldAfter > 0 ? (held * (before ?? 0m) + quantity * price) / heldAfter : before;
        (_, decimal stopAfter, StopSource sourceAfter) = after is { } mean ? trade.AfterAdd(mean, settings.MaxLossPercent, tick) : (trade.LimitBase, trade.Stop, trade.StopSource);

        decimal? gross = after is { } m ? heldAfter * (stopAfter - m) * sign : null;
        decimal entryValue = held * (before ?? 0m) + value;
        decimal? lossAtStop = gross is { } g ? g - entryValue * fee - heldAfter * stopAfter * fee : null;
        decimal? profitAtTarget = trade.Target is { } t && after is { } ma ? heldAfter * (t - ma) * sign - entryValue * fee - heldAfter * t * fee : null;
        decimal liquidation = after is { } la && la > 0 ? la * (1 - sign * (1m / leverage - MaintenanceMargin)) : 0m;

        decimal amountAfter = trade.TotalAmount + input.Amount;
        decimal? left = settings.MaxAmount is { } max ? Math.Max(0m, max - trade.TotalAmount) : null;
        bool waiting = input.Orders.Any(order => order.AddWaiting);
        // An add goes only once the entry ended: the fills of an add while the entry is still filling would be taken for it.
        bool entering = input.Orders.FirstOrDefault(order => order.Number == 1) is { Status: not TradeOrderStatus.Filled };

        var checks = new List<EntryCheck>
        {
            trade.OnShare
                ? new EntryCheck("open", false, "Добавка к сделке по акции пока не делается")
                : trade.State != TradeState.Open
                    ? new EntryCheck("open", false, "Добавка — только к открытой сделке")
                    : entering
                        ? new EntryCheck("open", false, "Вход сделки ещё не исполнился целиком")
                        : waiting
                            ? new EntryCheck("open", false, "Прошлая добавка ещё не исполнилась")
                            : new EntryCheck("open", true, "Сделка открыта, ждущей добавки нет"),
            Check("halt", !input.Counters.Halted, "Стоп-кран не сработал", "Добавка запрещена стоп-краном"),
            Check("trader", input.Counters.TraderAlive, "Торговый Worker работает", "Торговый Worker не работает"),
            settings.MaxAmount is { } maxAmount
                ? Check(
                    "amount",
                    amountAfter <= maxAmount,
                    $"Сумма на сделку {TradeTexts.Money(amountAfter)} из {TradeTexts.Money(maxAmount)} USDT",
                    $"Сделка стала бы {TradeTexts.Money(amountAfter)} USDT при пределе {TradeTexts.Money(maxAmount)}; добавить можно до {TradeTexts.Money(left ?? 0m)} USDT")
                : new EntryCheck("amount", false, "Предел суммы на сделку не задан"),
            settings.MaxTotalAmount is { } maxTotal
                ? Check(
                    "total",
                    input.Counters.OpenAmount + input.Amount <= maxTotal,
                    $"В сделках {TradeTexts.Money(input.Counters.OpenAmount + input.Amount)} из {TradeTexts.Money(maxTotal)} USDT",
                    $"В сделках было бы {TradeTexts.Money(input.Counters.OpenAmount + input.Amount)} USDT при пределе {TradeTexts.Money(maxTotal)}")
                : new EntryCheck("total", false, "Предел общей суммы не задан"),
            input.Account?.Free is { } free
                ? Check(
                    "free",
                    free >= needed,
                    $"Свободно {TradeTexts.Money(decimal.Round(free, 2))} USDT, залог добавки с комиссиями {TradeTexts.Money(decimal.Round(needed, 2))}",
                    $"Свободных USDT не хватает: свободно {TradeTexts.Money(decimal.Round(free, 2))} USDT, а нужно около {TradeTexts.Money(decimal.Round(needed, 0))}")
                : new EntryCheck("free", false, "Свободные USDT не прочитаны"),
            TradeTimeLeft(trade, settings, input.Now),
            !priced ? new EntryCheck("levels", false, "Цена пары неизвестна") : TradeLevels(trade, price),
            !priced
                ? new EntryCheck("pair", false, $"Цена {trade.Symbol} неизвестна: Bybit её не дал")
                : Check("pair", rules is { Trading: true }, $"{trade.Symbol} торгуется", $"{trade.Symbol} не торгуется на Bybit")
        };
        checks.AddRange(AccountChecks(new EntryInput(EntryIntent.Manual(trade.Symbol, side, null, null, null), settings, input.Amount, input.Account, price, rules, input.Counters with { PairTaken = true }, input.Now), trade.Symbol)
            .Where(check => check.Code is "key" or "margin"));
        checks.Add(Check(
            "minimum",
            rules is not null && quantity > 0 && quantity >= rules.MinQuantity && value >= rules.MinNotional,
            "Количество и стоимость не меньше минимума",
            "Сумма меньше минимума биржи для пары"));
        checks.Add(priced
            ? Check(
                "liquidation",
                Math.Abs(price - stopAfter) / price < 1m / (2 * leverage),
                $"Стоп {TradeTexts.Price(stopAfter)} ближе половины пути до ликвидации",
                $"Стоп {TradeTexts.Price(stopAfter)} дальше половины пути до ликвидации (≈ {Approximate(liquidation, tick)})")
            : new EntryCheck("liquidation", false, "Цена пары неизвестна"));

        return new AddCalculation(
            side,
            price,
            input.Amount,
            leverage,
            quantity,
            value,
            margin,
            trade.TotalAmount,
            amountAfter,
            held,
            heldAfter,
            before,
            after,
            trade.Stop,
            trade.StopSource,
            stopAfter,
            sourceAfter,
            settings.MaxLossPercent,
            gross,
            lossAtStop,
            trade.Target,
            profitAtTarget,
            liquidation,
            needed,
            left,
            AddLevels(input, after, heldAfter),
            checks);
    }

    // The levels of the plan not filled yet: as their orders stand now, and as they would be counted from the mean after the add
    // on the share of all the entries (change add-to-trade, design.md, decision 5).
    private static IReadOnlyList<AddLevel> AddLevels(AddInput input, decimal? after, decimal heldAfter)
    {
        Trade trade = input.Trade;
        if (trade.Plan.Levels.Count == 0 || after is not { } mean || input.Rules is not { } rules)
        {
            return [];
        }

        decimal entered = trade.Numbers.Entered + (heldAfter - trade.Numbers.Held);
        ProfitPlanPricing prices = ProfitPlanPrices.Of(trade.Plan, trade.Side, mean, (decimal)TradeCosts.Default.TakerFee, trade.Target, entered, rules);
        var filled = input.Orders.Where(order => order is { Purpose: TradeOrderPurpose.Milestone, Status: TradeOrderStatus.Filled, Level: { } }).Select(order => order.Level!.Value).ToHashSet();
        var levels = new List<AddLevel>();
        foreach (ProfitLevelPrice level in prices.Levels.Where(level => !filled.Contains(level.Number)))
        {
            TradeOrder? standing = input.Orders.Where(order => order.Purpose == TradeOrderPurpose.Milestone && order.Level == level.Number && order.Status is TradeOrderStatus.Pending or TradeOrderStatus.Sent && !order.CancelRequested)
                .MaxBy(order => order.Number);
            levels.Add(new AddLevel(level.Number, level.Trigger, standing?.Price, standing?.Price is null ? null : standing.Quantity, level.Price, level.Quantity));
        }

        return levels;
    }

    // The time left until the end of the trade not less than the margin of the settings; a trade by hand without an end passes.
    private static EntryCheck TradeTimeLeft(Trade trade, TradeSettings settings, DateTimeOffset now)
    {
        if (trade.Until is not { } until)
        {
            return new EntryCheck("time", true, "Срока нет — запас до срока не нужен");
        }

        TimeSpan left = until - now;
        string margin = TradeTexts.Span(settings.ExpiryMargin);
        return left >= settings.ExpiryMargin
            ? new EntryCheck("time", true, $"До срока сделки {TradeTexts.Span(left)}, запас {margin}")
            : new EntryCheck("time", false, $"До срока сделки меньше запаса {margin}");
    }

    // The price now not past the stop in force or the target of the trade.
    private static EntryCheck TradeLevels(Trade trade, decimal price)
    {
        int sign = (int)trade.Side;
        if ((price - trade.ActiveStop) * sign <= 0)
        {
            return new EntryCheck("levels", false, $"Цена {TradeTexts.Price(price)} прошла стоп сделки {TradeTexts.Price(trade.ActiveStop)}");
        }

        if (trade.Target is { } target && (target - price) * sign <= 0)
        {
            return new EntryCheck("levels", false, $"Цена {TradeTexts.Price(price)} прошла цель сделки {TradeTexts.Price(target)}");
        }

        return new EntryCheck("levels", true, "Цена не прошла стоп и цель сделки");
    }
}
