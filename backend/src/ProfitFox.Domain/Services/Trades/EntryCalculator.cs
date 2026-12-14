using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Ideas.Enums;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Domain.Services.Trades;

/// <summary>
///     The count of an entry and its checks (change take-idea-trades, design.md, decisions 7, 8 and 9): one pure function the
///     dialog and the entry both call with the data read anew. The quantity is the amount over the price now, down to the
///     step of the pair; the stop is the protective one; the levels are those of the idea, whenever the click; the loss and
///     the profit are estimated at the taker fee of <see cref="TradeCosts.Default" /> on both sides. The checks go in the
///     order of the dialog, and every one is told, passed or not.
/// </summary>
public static partial class EntryCalculator
{
    /// <summary>
    ///     The margin of maintenance the price of the liquidation is estimated with: that of the first tier of Bybit.
    /// </summary>
    public const decimal MaintenanceMargin = 0.005m;

    public static EntryCalculation Count(EntryInput input)
    {
        if (input.Share is { } share)
        {
            return CountShare(input, share);
        }

        EntryIntent intent = input.Intent;
        Idea? idea = intent.Idea;
        string symbol = intent.Symbol;
        TradeSettings settings = input.Settings;
        TradeSide side = intent.Side;
        int sign = (int)side;
        decimal price = input.Price;
        int leverage = settings.Leverage ?? 1;
        decimal fee = (decimal)TradeCosts.Default.TakerFee;
        PairRules? rules = input.Rules;

        // The levels of the idea, or those typed by hand (change add-manual-trades, design.md, decision 3): the typed stop is
        // counted by the limit as the stop of an idea.
        decimal? entry = idea is null ? null : Levels(idea).Entry;
        (decimal? ideaStop, decimal? ideaTarget) = (intent.Stop, intent.Target);
        decimal step = rules?.QuantityStep ?? 0m;
        decimal quantity = price > 0 ? input.Amount / price : 0m;
        quantity = step > 0 ? decimal.Floor(quantity / step) * step : quantity;
        decimal value = quantity * price;
        decimal margin = value / leverage;
        decimal tick = rules?.TickSize ?? 0m;

        decimal? stop = null, limitStop = null;
        StopSource? source = null;
        // A pair the exchange gives no price for: nothing is counted from the price, and the checks say so.
        bool priced = price > 0;
        if (priced && settings.MaxLossPercent is { } maxLoss)
        {
            (decimal stopPrice, StopSource stopSource, decimal limit) = ProtectiveStop.Of(side, price, ideaStop, maxLoss, tick);
            (stop, source, limitStop) = (stopPrice, stopSource, limit);
        }
        else if (priced && ideaStop is { } onlyIdea)
        {
            (stop, source) = (ProtectiveStop.ToStep(onlyIdea, tick, MidpointRounding.AwayFromZero), StopSource.Idea);
        }

        decimal? target = ideaTarget is { } goal ? ProtectiveStop.ToStep(goal, tick, MidpointRounding.AwayFromZero) : null;
        decimal? lossAtStop = stop is { } s ? quantity * (s - price) * sign - value * fee - quantity * s * fee : null;
        decimal? profitAtTarget = target is { } t ? quantity * (t - price) * sign - value * fee - quantity * t * fee : null;
        decimal liquidation = priced ? price * (1 - sign * (1m / leverage - MaintenanceMargin)) : 0m;
        decimal needed = margin + 2 * value * fee;

        var checks = new List<EntryCheck>
        {
            Limits(settings),
            Check("halt", !input.Counters.Halted, "Стоп-кран не сработал", "Вход запрещён стоп-краном"),
            Check("trader", input.Counters.TraderAlive, "Торговый Worker работает", "Торговый Worker не работает")
        };
        if (idea is not null)
        {
            checks.Add(Check("idea", idea.State == IdeaState.Open, "Идея открыта", "Идея закрыта"));
            checks.Add(TimeLeft(idea, settings, input.Now));
            checks.Add(priced ? PriceLevels(side, price, ideaStop, ideaTarget) : new EntryCheck("levels", false, "Цена пары неизвестна"));
        }
        else
        {
            checks.Add(priced ? TypedLevels(side, price, ideaStop, ideaTarget) : new EntryCheck("levels", false, "Цена пары неизвестна"));
            checks.Add(EndLeft(intent.Until, settings, input.Now));
        }

        checks.Add(!priced ? new EntryCheck("pair", false, $"Цена {symbol} неизвестна: Bybit её не дал") : Check("pair", rules is { Trading: true }, $"{symbol} торгуется", $"{symbol} не торгуется на Bybit"));
        checks.AddRange(AccountChecks(input, symbol));
        checks.Add(AmountLimit(settings, input.Amount));
        checks.Add(OpenCount(settings, input.Counters));
        checks.Add(TotalAmount(settings, input.Counters, input.Amount));
        checks.Add(Check(
            "minimum",
            rules is not null && quantity > 0 && quantity >= rules.MinQuantity && value >= rules.MinNotional,
            "Количество и стоимость не меньше минимума",
            "Сумма меньше минимума биржи для пары"));
        checks.Add(rules is null
            ? new EntryCheck("leverage", false, "Плечо пары неизвестно")
            : Check("leverage", leverage <= rules.MaxLeverage, $"Плечо {leverage}× не больше максимума пары", $"Плечо {leverage}× больше максимума пары {TradeTexts.Price(rules.MaxLeverage)}×"));
        // The limit of the loss has no upper bound, so the stop may be beyond the liquidation: the entry goes, and the check
        // tells that the liquidation then comes first.
        checks.Add(stop is { } guard && priced
            ? new EntryCheck("liquidation", true, LiquidationText("Стоп", guard, liquidation, sign, tick))
            : new EntryCheck("liquidation", false, "Стопа нет: задайте предел потери на сделку"));
        checks.Add(input.Account?.Free is { } free
            ? Check("free", free >= needed, "Свободных USDT хватает", $"Свободных USDT не хватает: {TradeTexts.Money(decimal.Round(free, 2))} из {TradeTexts.Money(decimal.Round(needed, 2))}")
            : new EntryCheck("free", false, "Свободные USDT не прочитаны"));

        return new EntryCalculation(
            side,
            price,
            input.Amount,
            leverage,
            quantity,
            value,
            margin,
            entry,
            ideaStop,
            idea is null ? null : ideaTarget,
            stop,
            source,
            limitStop,
            stop is { } d && priced ? (d - price) / price : null,
            target,
            target is { } g && priced ? (g - price) / price : null,
            lossAtStop,
            profitAtTarget,
            liquidation,
            needed,
            // An idea of a share has no entry here (change add-moex-ideas, design.md, decision 9); an idea of a pair always has
            // an end, an entry by hand the one typed or none.
            intent.Until,
            checks,
            Profit(settings, side, priced ? price : 0m, target, quantity, rules));
    }

    /// <summary>
    ///     The plan of the protection of the profit the trade would get, in prices from the price now and the taker fee (change
    ///     add-profit-protection, design.md, decision 3): off while the switch is off, empty when no part is set.
    /// </summary>
    /// <summary>
    ///     The entry into an idea of a share (change take-moex-idea-trades, design.md, decisions 3 and 4; spec idea-trades
    ///     «Размер сделки по акции», «Расчёт входа по акции», «Вход только в основную сессию», «Шорт по акции», spec trade-risk
    ///     «Свободные рубли счёта»): whole lots by the price of the broker, the value and the estimates in roubles by the fee of
    ///     the set of T-Invest, no leverage and no plan, the end in trading time, and the checks in their order.
    /// </summary>
    private static EntryCalculation CountShare(EntryInput input, ShareEntry share)
    {
        Idea idea = input.Idea ?? throw new ArgumentException("An entry into a share is always by an idea.", nameof(input));
        TradeSettings settings = input.Settings;
        TradeSide side = idea.Side == EntrySide.Long ? TradeSide.Long : TradeSide.Short;
        int sign = (int)side;
        decimal price = input.Price;
        bool priced = price > 0;
        decimal fee = (settings.FeePercent ?? 0m) / 100m;
        decimal lot = share.Terms?.Lot ?? 1m;
        decimal tick = share.Terms?.PriceStep ?? 0m;
        long lots = priced && lot > 0 ? (long)decimal.Floor(input.Amount / (price * lot)) : 0;
        decimal quantity = lots * lot;
        decimal value = quantity * price;

        (decimal entry, decimal? ideaStop, decimal? ideaTarget) = Levels(idea);
        decimal? stop = null, limitStop = null;
        StopSource? source = null;
        if (priced && settings.MaxLossPercent is { } maxLoss)
        {
            (decimal stopPrice, StopSource stopSource, decimal limit) = ProtectiveStop.Of(side, price, ideaStop, maxLoss, tick);
            (stop, source, limitStop) = (stopPrice, stopSource, limit);
        }
        else if (priced && ideaStop is { } onlyIdea)
        {
            (stop, source) = (ProtectiveStop.ToStep(onlyIdea, tick, MidpointRounding.AwayFromZero), StopSource.Idea);
        }

        decimal? target = ideaTarget is { } goal ? ProtectiveStop.ToStep(goal, tick, MidpointRounding.AwayFromZero) : null;
        decimal? lossAtStop = stop is { } s ? quantity * (s - price) * sign - value * fee - quantity * s * fee : null;
        decimal? profitAtTarget = target is { } t ? quantity * (t - price) * sign - value * fee - quantity * t * fee : null;
        decimal needed = value + 2 * value * fee;

        TradingCalendar calendar = share.Calendar;
        DateTimeOffset? end = calendar.Add(idea.Moment, idea.After);
        TimeSpan left = idea.After - calendar.Elapsed(idea.Moment, input.Now);
        DateOnly today = TradingCalendar.DayOf(input.Now);
        bool open = calendar.SessionOf(today) is { } session && session.Start <= input.Now && input.Now < session.End;
        DateTimeOffset? opens = open ? null : calendar.NextOpen(input.Now);

        var checks = new List<EntryCheck>
        {
            Check("switch", share.TradingEnabled, "Торговля по акциям включена на сервере", "Торговля по акциям выключена на сервере"),
            ShareLimits(settings),
            Check("halt", !input.Counters.Halted, "Стоп-кран Т-Инвест не сработал", "Вход по акциям запрещён стоп-краном Т-Инвест"),
            Check("trader", input.Counters.TraderAlive, "Торговый Worker работает", "Торговый Worker не работает"),
            Check("idea", idea.State == IdeaState.Open, "Идея открыта", "Идея закрыта"),
            open
                ? new EntryCheck("session", true, "Основная сессия открыта")
                : new EntryCheck("session", false, opens is { } next ? $"Основная сессия закрыта, откроется {Opening(input.Now, next)}" : "Основная сессия закрыта, время открытия неизвестно"),
            Check(
                "time",
                left >= settings.ExpiryMargin,
                "До срока идеи больше запаса",
                $"До срока идеи {TradeTexts.LessThanMinutes((int)Math.Round(settings.ExpiryMargin.TotalMinutes))} торгового времени"),
            priced ? PriceLevels(side, price, ideaStop, ideaTarget) : new EntryCheck("levels", false, "Цена акции неизвестна"),
            share.Terms is null
                ? new EntryCheck("pair", false, $"{idea.Symbol} нет среди акций стенда")
                : !priced ? new EntryCheck("pair", false, $"Цена {idea.Symbol} неизвестна: брокер её не дал")
                : share.BrokerOpen switch
                {
                    true => new EntryCheck("pair", true, $"{idea.Symbol} торгуется по рынку"),
                    false => new EntryCheck("pair", false, "Акция сейчас не торгуется по рынку"),
                    null => new EntryCheck("pair", false, share.Paused ?? "Состояние торгов акцией не прочитано")
                }
        };
        EntryAccount? account = input.Account;
        checks.Add(account is null
            ? new EntryCheck("key", false, "Аккаунт не выбран: добавьте аккаунт Т-Инвест в «Аккаунтах»")
            : account.KeyProblem is { } problem ? new EntryCheck("key", false, problem) : new EntryCheck("key", true, "Токен аккаунта действует, доступ полный"));
        checks.Add(Check("pairTrade", !input.Counters.PairTaken, $"По {idea.Symbol} сделок нет", "По акции уже есть сделка"));
        checks.Add(Check("position", input.Counters.PairTaken || share.Foreign == 0, $"По {idea.Symbol} на счёте нет позиции", "По акции на счёте есть позиция не из стенда"));
        checks.Add(settings.MaxAmount is { } maxAmount
            ? Check("amount", input.Amount <= maxAmount, $"Сумма не больше {TradeTexts.Money(maxAmount)} ₽", $"Сумма больше предела {TradeTexts.Money(maxAmount)} ₽")
            : new EntryCheck("amount", false, "Предел суммы на сделку не задан"));
        checks.Add(OpenCount(settings, input.Counters));
        checks.Add(settings.MaxTotalAmount is { } maxTotal
            ? Check(
                "total",
                input.Counters.OpenAmount + input.Amount <= maxTotal,
                $"В сделках {TradeTexts.Money(input.Counters.OpenAmount)} из {TradeTexts.Money(maxTotal)} ₽",
                $"В сделках было бы {TradeTexts.Money(input.Counters.OpenAmount + input.Amount)} ₽ при пределе {TradeTexts.Money(maxTotal)}")
            : new EntryCheck("total", false, "Предел общей суммы не задан"));
        checks.Add(priced
            ? Check("minimum", lots >= 1, $"{lots} {TradeTexts.Lots(lots)} · {TradeTexts.Price(quantity)} акций", $"Сумма меньше одного лота, лот стоит {TradeTexts.Money(decimal.Round(price * lot, 2))} ₽")
            : new EntryCheck("minimum", false, "Цена лота неизвестна"));
        if (side == TradeSide.Short)
        {
            checks.Add(Check("shorts", share.TradingEnabled && share.ShortsEnabled, "Шорты по акциям включены на сервере", "Шорты по акциям выключены на сервере"));
            checks.Add(Check("shortAllowed", share.Terms?.ShortEnabled == true, "Шорт разрешён по акции", "Брокер не даёт шортить эту акцию"));
            checks.Add(share.Margin switch
            {
                true => new EntryCheck("margin", true, "Маржинальная торговля включена"),
                false => new EntryCheck("margin", false, "На счёте выключена маржинальная торговля, включите её у брокера"),
                null => new EntryCheck("margin", false, share.Paused ?? "Маржинальная торговля счёта не прочитана")
            });
            checks.Add(share.ShortLots is { } available
                ? Check("shortLots", available >= lots && lots > 0, $"Брокер даёт продать {available} {TradeTexts.Lots(available)}", $"Брокер даёт продать в шорт {available} {TradeTexts.Lots(available)}, нужно {lots}")
                : new EntryCheck("shortLots", false, share.Paused ?? "Доступные для шорта лоты не прочитаны"));
        }
        else
        {
            checks.Add(share.Recounting
                ? new EntryCheck("free", false, "Брокер пересчитывает лимиты счёта, повторите через минуту")
                : share.Free is { } free
                    ? Check("free", free >= needed, "Свободных рублей хватает", $"Свободных рублей не хватает: свободно {TradeTexts.Money(decimal.Round(free, 2))} ₽, а нужно около {TradeTexts.Money(decimal.Round(needed, 0))}")
                    : new EntryCheck("free", false, share.Paused ?? "Свободные рубли не прочитаны"));
        }

        return new EntryCalculation(
            side,
            price,
            input.Amount,
            1,
            quantity,
            value,
            value,
            entry,
            ideaStop,
            ideaTarget,
            stop,
            source,
            limitStop,
            stop is { } d && priced ? (d - price) / price : null,
            target,
            target is { } g && priced ? (g - price) / price : null,
            lossAtStop,
            profitAtTarget,
            0m,
            needed,
            end ?? idea.Until ?? idea.Moment + idea.After,
            checks,
            new EntryProfitPlan(EntryProfitState.Off, ProfitPlan.None, null))
        {
            Currency = "RUB",
            Lots = lots,
            Lot = lot,
            TradingLeft = left > TimeSpan.Zero ? left : TimeSpan.Zero,
            UntilKnown = end is not null,
            Opens = opens
        };
    }

    /// <summary>
    ///     When the main session opens, in the words of the bench and the time of Moscow: «сегодня в 10:00», «завтра в 10:00»,
    ///     «в понедельник в 10:00».
    /// </summary>
    public static string Opening(DateTimeOffset now, DateTimeOffset opens)
    {
        DateTimeOffset local = opens.ToOffset(TradingCalendar.Moscow);
        var day = DateOnly.FromDateTime(local.Date);
        var today = DateOnly.FromDateTime(now.ToOffset(TradingCalendar.Moscow).Date);
        string clock = local.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        if (day == today)
        {
            return $"сегодня в {clock}";
        }

        if (day == today.AddDays(1))
        {
            return $"завтра в {clock}";
        }

        string weekday = day.DayOfWeek switch
        {
            DayOfWeek.Monday => "в понедельник",
            DayOfWeek.Tuesday => "во вторник",
            DayOfWeek.Wednesday => "в среду",
            DayOfWeek.Thursday => "в четверг",
            DayOfWeek.Friday => "в пятницу",
            DayOfWeek.Saturday => "в субботу",
            _ => "в воскресенье"
        };
        return $"{weekday} в {clock}";
    }

    private static EntryCheck ShareLimits(TradeSettings settings)
    {
        IReadOnlyList<string> missing = TradeSettingsRules.Missing(settings, Exchange.TInvest);
        return missing.Count == 0
            ? new EntryCheck("limits", true, "Пределы Т-Инвест заданы")
            : new EntryCheck("limits", false, $"Задайте пределы Т-Инвест в разделе «Риск»: {string.Join(", ", missing)}");
    }

    private static EntryProfitPlan Profit(TradeSettings settings, TradeSide side, decimal price, decimal? target, decimal quantity, PairRules? rules)
    {
        if (!settings.ProfitProtection)
        {
            return new EntryProfitPlan(EntryProfitState.Off, settings.Profit, null);
        }

        if (settings.Profit.Empty)
        {
            return new EntryProfitPlan(EntryProfitState.Empty, settings.Profit, null);
        }

        ProfitPlanPricing? prices = price > 0 && rules is not null
            ? ProfitPlanPrices.Of(settings.Profit, side, price, (decimal)TradeCosts.Default.TakerFee, target, quantity, rules)
            : null;
        return new EntryProfitPlan(EntryProfitState.Planned, settings.Profit, prices);
    }

    /// <summary>
    ///     The entry, stop and target of the idea in prices: from its entry, or from the close of its candle before it.
    /// </summary>
    public static (decimal Entry, decimal? Stop, decimal? Target) Levels(Idea idea)
    {
        double entry = idea.ShownEntry;
        double direction = idea.Side == EntrySide.Long ? 1 : -1;
        return ((decimal)entry,
            idea.Stop is { } stop ? (decimal)(entry * (1 - direction * stop)) : null,
            idea.Target is { } target ? (decimal)(entry * (1 + direction * target)) : null);
    }

    private static EntryCheck Limits(TradeSettings settings)
    {
        IReadOnlyList<string> missing = TradeSettingsRules.Missing(settings);
        return missing.Count == 0
            ? new EntryCheck("limits", true, "Пределы заданы")
            : new EntryCheck("limits", false, $"Задайте пределы в разделе «Риск»: {string.Join(", ", missing)}");
    }

    private static EntryCheck TimeLeft(Idea idea, TradeSettings settings, DateTimeOffset now)
    {
        int minutes = (int)Math.Round(settings.ExpiryMargin.TotalMinutes);
        return Check("time", idea.Until is { } until && until - now >= settings.ExpiryMargin, "До срока идеи больше запаса", $"До срока идеи {TradeTexts.LessThanMinutes(minutes)}");
    }

    private static EntryCheck PriceLevels(TradeSide side, decimal price, decimal? stop, decimal? target)
    {
        string now = TradeTexts.Price(price);
        if (side == TradeSide.Long)
        {
            if (stop is { } low && price <= low)
            {
                return new EntryCheck("levels", false, $"Цена {now} уже ниже стопа идеи {TradeTexts.Price(decimal.Round(low, 8))}");
            }

            if (target is { } high && price >= high)
            {
                return new EntryCheck("levels", false, $"Цена {now} уже выше цели идеи {TradeTexts.Price(decimal.Round(high, 8))}");
            }
        }
        else
        {
            if (stop is { } high && price >= high)
            {
                return new EntryCheck("levels", false, $"Цена {now} уже выше стопа идеи {TradeTexts.Price(decimal.Round(high, 8))}");
            }

            if (target is { } low && price <= low)
            {
                return new EntryCheck("levels", false, $"Цена {now} уже ниже цели идеи {TradeTexts.Price(decimal.Round(low, 8))}");
            }
        }

        return new EntryCheck("levels", true, "Цена не прошла стоп и цель идеи");
    }

    /// <summary>
    ///     The stop and the target typed by hand on their sides of the price now (change add-manual-trades, design.md, decision
    ///     3; spec manual-trades «Проверки ручного входа»): the stop on the side of the loss, the target on the side of the profit.
    /// </summary>
    private static EntryCheck TypedLevels(TradeSide side, decimal price, decimal? stop, decimal? target)
    {
        string now = TradeTexts.Price(price);
        bool isLong = side == TradeSide.Long;
        string name = isLong ? "лонга" : "шорта";
        if (stop is { } s && (price - s) * (int)side <= 0)
        {
            return new EntryCheck("levels", false, $"Стоп {name} {TradeTexts.Price(s)} {Beside(s, price)} цены {now}");
        }

        if (target is { } t && (t - price) * (int)side <= 0)
        {
            return new EntryCheck("levels", false, $"Цель {name} {TradeTexts.Price(t)} {Beside(t, price)} цены {now}");
        }

        return new EntryCheck("levels", true, "Стоп и цель по свою сторону от цены");
    }

    private static string Beside(decimal level, decimal price)
    {
        return level > price ? "выше" : level < price ? "ниже" : "на уровне";
    }

    /// <summary>
    ///     The end typed by hand not nearer than <see cref="Trade.EndMargin" /> from now, nor than the margin of the settings the
    ///     trading Worker refuses to send an entry by (review of change add-manual-trades); none passes (design.md, decision 3).
    /// </summary>
    private static EntryCheck EndLeft(DateTimeOffset? until, TradeSettings settings, DateTimeOffset now)
    {
        if (until is not { } end)
        {
            return new EntryCheck("until", true, "Без срока: по сроку не закроется");
        }

        TimeSpan margin = settings.ExpiryMargin > Trade.EndMargin ? settings.ExpiryMargin : Trade.EndMargin;
        int minutes = (int)Math.Round(margin.TotalMinutes);
        return minutes <= 1
            ? Check("until", end - now >= margin, "Срок не ближе минуты", "Срок ближе минуты")
            : Check("until", end - now >= margin, "До срока больше запаса", $"До срока {TradeTexts.LessThanMinutes(minutes)}");
    }

    private static IEnumerable<EntryCheck> AccountChecks(EntryInput input, string symbol)
    {
        EntryAccount? account = input.Account;
        if (account is null)
        {
            yield return new EntryCheck("key", false, "Аккаунт не выбран: добавьте аккаунт в «Аккаунтах»");
            yield return new EntryCheck("margin", false, "Режим маржи не прочитан");
            yield return new EntryCheck("oneWay", false, "Режим позиции не прочитан");
            yield return Check("pairTrade", !input.Counters.PairTaken, $"По {symbol} сделок нет", "По паре уже есть сделка");
            yield return new EntryCheck("position", false, "Позиции аккаунта не прочитаны");
            yield break;
        }

        yield return account.KeyProblem is { } problem ? new EntryCheck("key", false, problem) : new EntryCheck("key", true, "Ключ аккаунта действует и без права вывода");
        yield return account.KeyProblem is not null
            ? new EntryCheck("margin", false, "Режим маржи не прочитан: ключ не принят")
            : account.MarginMode switch
            {
                "ISOLATED_MARGIN" => new EntryCheck("margin", true, "Аккаунт в режиме изолированной маржи"),
                "REGULAR_MARGIN" => new EntryCheck("margin", false, "Аккаунт в режиме кросс-маржи, переключите его на Bybit на изолированную маржу"),
                "PORTFOLIO_MARGIN" => new EntryCheck("margin", false, "Аккаунт в режиме портфельной маржи, переключите его на Bybit на изолированную маржу"),
                null => new EntryCheck("margin", false, "Bybit не назвал режим маржи аккаунта"),
                { } other => new EntryCheck("margin", false, $"Режим маржи аккаунта {other} стенд не знает")
            };

        IReadOnlyList<ExchangePosition> positions = [.. account.Positions.Where(position => position.Symbol == symbol)];
        yield return account.KeyProblem is not null
            ? new EntryCheck("oneWay", false, "Режим позиции не прочитан: ключ не принят")
            : Check("oneWay", positions.All(position => position.OneWay), "Пара в одностороннем режиме", "Пара в режиме хеджа, переключите её на Bybit в односторонний режим");
        yield return Check("pairTrade", !input.Counters.PairTaken, $"По {symbol} сделок нет", "По паре уже есть сделка");
        yield return account.KeyProblem is not null
            ? new EntryCheck("position", false, "Позиции не прочитаны: ключ не принят")
            : Check("position", input.Counters.PairTaken || positions.All(position => position.Size == 0), $"По {symbol} позиций нет", "По паре на аккаунте есть позиция не из стенда");
    }

    private static EntryCheck AmountLimit(TradeSettings settings, decimal amount)
    {
        return settings.MaxAmount is { } max
            ? Check("amount", amount <= max, $"Сумма не больше {TradeTexts.Money(max)} USDT", $"Сумма больше предела {TradeTexts.Money(max)} USDT")
            : new EntryCheck("amount", false, "Предел суммы на сделку не задан");
    }

    private static EntryCheck OpenCount(TradeSettings settings, EntryCounters counters)
    {
        return settings.MaxOpenTrades is { } max
            ? Check("open", counters.OpenTrades < max, $"Открытых сделок {counters.OpenTrades} из {max}", $"Открыто {counters.OpenTrades} сделок из {max}")
            : new EntryCheck("open", false, "Предел числа открытых сделок не задан");
    }

    private static EntryCheck TotalAmount(TradeSettings settings, EntryCounters counters, decimal amount)
    {
        if (settings.MaxTotalAmount is not { } max)
        {
            return new EntryCheck("total", false, "Предел общей суммы не задан");
        }

        decimal after = counters.OpenAmount + amount;
        return Check("total", after <= max, $"В сделках {TradeTexts.Money(counters.OpenAmount)} из {TradeTexts.Money(max)} USDT", $"В сделках было бы {TradeTexts.Money(after)} USDT при пределе {TradeTexts.Money(max)}");
    }

    // Where the stop stands against the liquidation: nearer, or beyond it, so that the liquidation comes first.
    private static string LiquidationText(string stopName, decimal stop, decimal liquidation, int sign, decimal tick)
    {
        return (stop - liquidation) * sign > 0
            ? $"{stopName} ближе ликвидации (≈ {Approximate(liquidation, tick)})"
            : $"{stopName} за ликвидацией (≈ {Approximate(liquidation, tick)}): раньше сработает ликвидация";
    }

    private static string Approximate(decimal price, decimal tick)
    {
        decimal step = tick > 0 ? tick * 10 : 0.01m;
        return TradeTexts.Price(ProtectiveStop.ToStep(price, step, MidpointRounding.AwayFromZero));
    }

    private static EntryCheck Check(string code, bool passed, string ok, string refused)
    {
        return new EntryCheck(code, passed, passed ? ok : refused);
    }
}
