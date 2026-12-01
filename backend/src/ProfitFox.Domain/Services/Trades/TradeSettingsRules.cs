using System.Globalization;

using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Domain.Services.Trades;

/// <summary>
///     The rules of the settings of the risk module (change take-idea-trades, design.md, decisions 8 and 9; spec trade-risk
///     «Настройки риска», «Сроки и попытки», «Стоп ближе ликвидации», «Без пределов входа нет»). Every refused field is told
///     at once, each at its field, in the order of the page.
/// </summary>
public static class TradeSettingsRules
{
    public const int MaxLeverage = 20;

    public static readonly TimeSpan MinExpiryMargin = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan MaxExpiryMargin = TimeSpan.FromMinutes(60);
    public static readonly TimeSpan MinEntryWait = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MaxEntryWait = TimeSpan.FromSeconds(120);
    public const int MinStopAttempts = 1;
    public const int MaxStopAttempts = 10;

    // The bounds of the plan of the protection of the profit, in percent (change add-profit-protection, proposal.md).
    public const decimal MinBreakevenTrigger = 0.2m;
    public const decimal MaxBreakevenTrigger = 20m;
    public const int MaxLevels = 5;
    public const decimal MinLevelTrigger = 0.1m;
    public const decimal MaxLevelTrigger = 50m;
    public const decimal MinTrailingTrigger = 0.1m;
    public const decimal MaxTrailingTrigger = 50m;
    public const decimal MinTrailingDistance = 0.1m;
    public const decimal MaxTrailingDistance = 20m;

    /// <summary>
    ///     Every problem of the settings; empty when they can be saved. A limit may be left empty: the entry then is refused,
    ///     not the save.
    /// </summary>
    // The bounds of the set of T-Invest (change take-moex-idea-trades, spec trade-risk «Набор риска Т-Инвест»): the loss on a
    // trade below half the way to the liquidation at the leverage 1, the fee of the broker per side in percent.
    public const decimal MaxShareLossPercent = 50m;
    public const decimal MaxFeePercent = 1m;

    /// <summary>
    ///     The problems of the set of an exchange (change take-moex-idea-trades, design.md, decision 9): the set of Bybit as
    ///     before; the set of T-Invest has no leverage and no plan, a loss on a trade below 50 % and the fee of the broker from
    ///     0 to 1 %.
    /// </summary>
    public static IReadOnlyList<SettingsProblem> Check(TradeSettings settings, Exchange exchange)
    {
        if (exchange == Exchange.Bybit)
        {
            return Check(settings);
        }

        var problems = Check(settings with { Leverage = null, Profit = ProfitPlan.None, ProfitProtection = false }).Select(problem => problem with { Reason = problem.Reason.Replace(" USDT", " ₽", StringComparison.Ordinal) }).ToList();
        if (settings.Leverage is not null)
        {
            problems.Add(new SettingsProblem("leverage", "NotShares", "у акций плеча нет"));
        }

        if (settings.ProfitProtection || !settings.Profit.Empty)
        {
            problems.Add(new SettingsProblem("profitProtection", "NotShares", "фиксация прибыли на акции не действует"));
        }

        if (settings.MaxLossPercent is { } loss && loss >= MaxShareLossPercent)
        {
            problems.Add(new SettingsProblem("maxLossPercent", "TooWide", $"предел потери должен быть меньше {Number(MaxShareLossPercent)} %"));
        }

        if (settings.FeePercent is { } fee && fee is < 0 or > MaxFeePercent)
        {
            problems.Add(new SettingsProblem("feePercent", "Range", "комиссия брокера — от 0 до 1 %"));
        }

        return problems;
    }

    /// <summary>
    ///     The limits not set of the set of an exchange: of Bybit as before; of T-Invest the same without the leverage and with
    ///     the fee of the broker.
    /// </summary>
    public static IReadOnlyList<string> Missing(TradeSettings settings, Exchange exchange)
    {
        if (exchange == Exchange.Bybit)
        {
            return Missing(settings);
        }

        var missing = Missing(settings with { Leverage = 1 }).ToList();
        if (settings.FeePercent is null)
        {
            missing.Add("комиссия брокера");
        }

        return missing;
    }

    public static IReadOnlyList<SettingsProblem> Check(TradeSettings settings)
    {
        var problems = new List<SettingsProblem>();
        if (settings.DefaultAmount is { } amount)
        {
            if (amount <= 0)
            {
                problems.Add(new SettingsProblem("defaultAmount", "Positive", "сумма по умолчанию — больше нуля"));
            }
            else if (settings.MaxAmount is { } max && amount > max)
            {
                problems.Add(new SettingsProblem("defaultAmount", "AboveLimit", $"сумма по умолчанию больше предела на сделку {Number(max)} USDT"));
            }
        }

        if (settings.Leverage is { } leverage && leverage is < 1 or > MaxLeverage)
        {
            problems.Add(new SettingsProblem("leverage", "Range", $"плечо — целое от 1 до {MaxLeverage}"));
        }

        if (settings.MaxAmount is <= 0)
        {
            problems.Add(new SettingsProblem("maxAmount", "Positive", "предел на сделку — больше нуля"));
        }

        if (settings.MaxOpenTrades is { } open && open < 1)
        {
            problems.Add(new SettingsProblem("maxOpenTrades", "Positive", "число открытых сделок — целое от 1"));
        }

        if (settings.MaxTotalAmount is <= 0)
        {
            problems.Add(new SettingsProblem("maxTotalAmount", "Positive", "общая сумма — больше нуля"));
        }

        if (settings.MaxLossPercent is { } loss)
        {
            if (loss <= 0)
            {
                problems.Add(new SettingsProblem("maxLossPercent", "Positive", "предел потери — больше нуля"));
            }
            else if (settings.Leverage is { } lever and >= 1 and <= MaxLeverage && loss >= HalfWayToLiquidation(lever))
            {
                problems.Add(new SettingsProblem("maxLossPercent", "TooWide", $"при плече {lever}× предел потери должен быть меньше {HalfWayText(lever)} %"));
            }
        }

        if (settings.MaxDayLoss is <= 0)
        {
            problems.Add(new SettingsProblem("maxDayLoss", "Positive", "убыток за день — больше нуля"));
        }

        if (settings.ExpiryMargin < MinExpiryMargin || settings.ExpiryMargin > MaxExpiryMargin || settings.ExpiryMargin.Ticks % TimeSpan.TicksPerMinute != 0)
        {
            problems.Add(new SettingsProblem("expiryMarginMinutes", "Range", "запас до срока — от 1 до 60 минут"));
        }

        if (settings.EntryWait < MinEntryWait || settings.EntryWait > MaxEntryWait || settings.EntryWait.Ticks % TimeSpan.TicksPerSecond != 0)
        {
            problems.Add(new SettingsProblem("entryWaitSeconds", "Range", "ждать приёма входа — от 10 до 120 секунд"));
        }

        if (settings.StopAttempts is < MinStopAttempts or > MaxStopAttempts)
        {
            problems.Add(new SettingsProblem("stopAttempts", "Range", "попыток вернуть стоп — от 1 до 10"));
        }

        problems.AddRange(CheckProfit(settings.Profit));
        return problems;
    }

    /// <summary>
    ///     The problems of the plan of the protection of the profit (change add-profit-protection, spec trade-profit-protection
    ///     «Параметры фиксации прибыли»), whether the switch is on or off: the trigger of the breakeven; the levels — at most
    ///     five, each trigger in its bounds and none repeated, each share a whole percent, the shares at most 100 in all —, told
    ///     once each at the field of the levels; and the trailing stop, both of its numbers or neither, each in its bounds.
    /// </summary>
    public static IReadOnlyList<SettingsProblem> CheckProfit(ProfitPlan plan)
    {
        var problems = new List<SettingsProblem>();
        if (plan.BreakevenTrigger is { } breakeven && breakeven is < MinBreakevenTrigger or > MaxBreakevenTrigger)
        {
            problems.Add(new SettingsProblem("breakevenTrigger", "Range", "порог безубытка — от 0.2 до 20 %"));
        }

        IReadOnlyList<ProfitLevel> levels = plan.Levels;
        if (levels.Count > MaxLevels)
        {
            problems.Add(new SettingsProblem("profitLevels", "TooMany", "рубежей не больше пяти"));
        }

        if (levels.Any(level => level.Trigger is < MinLevelTrigger or > MaxLevelTrigger))
        {
            problems.Add(new SettingsProblem("profitLevels", "Range", "порог рубежа — от 0.1 до 50 %"));
        }

        if (levels.GroupBy(level => level.Trigger).FirstOrDefault(group => group.Count() > 1) is { } repeated)
        {
            problems.Add(new SettingsProblem("profitLevels", "Repeat", $"пороги рубежей не повторяются: +{Number(repeated.Key)} %"));
        }

        if (levels.Any(level => level.Share < 1 || level.Share % 1 != 0))
        {
            problems.Add(new SettingsProblem("profitLevels", "Share", "доля рубежа — целое от 1 до 100 %"));
        }

        decimal total = levels.Sum(level => level.Share);
        if (total > 100)
        {
            problems.Add(new SettingsProblem("profitLevels", "Total", $"сумма долей не больше 100 %: сейчас {Number(total)} %"));
        }

        if (plan.TrailingTrigger is null && plan.TrailingDistance is not null)
        {
            problems.Add(new SettingsProblem("trailingTrigger", "Half", "порог включения задаётся вместе с расстоянием"));
        }
        else if (plan.TrailingTrigger is { } trigger && trigger is < MinTrailingTrigger or > MaxTrailingTrigger)
        {
            problems.Add(new SettingsProblem("trailingTrigger", "Range", "включить после — от 0.1 до 50 %"));
        }

        if (plan.TrailingDistance is null && plan.TrailingTrigger is not null)
        {
            problems.Add(new SettingsProblem("trailingDistance", "Half", "расстояние задаётся вместе с порогом включения"));
        }
        else if (plan.TrailingDistance is { } distance && distance is < MinTrailingDistance or > MaxTrailingDistance)
        {
            problems.Add(new SettingsProblem("trailingDistance", "Range", "расстояние — от 0.1 до 20 %"));
        }

        return problems;
    }

    /// <summary>
    ///     The limits not set, by the names of the page, in its order: the leverage, the amount of a trade, the number of
    ///     open trades, the amount in all, the loss of a trade and the loss of a day. Empty when a trade may be entered.
    /// </summary>
    public static IReadOnlyList<string> Missing(TradeSettings settings)
    {
        var missing = new List<string>();
        if (settings.Leverage is null)
        {
            missing.Add("плечо");
        }

        if (settings.MaxAmount is null)
        {
            missing.Add("сумма на сделку");
        }

        if (settings.MaxOpenTrades is null)
        {
            missing.Add("число открытых сделок");
        }

        if (settings.MaxTotalAmount is null)
        {
            missing.Add("общая сумма в сделках");
        }

        if (settings.MaxLossPercent is null)
        {
            missing.Add("потеря на сделку");
        }

        if (settings.MaxDayLoss is null)
        {
            missing.Add("убыток за день");
        }

        return missing;
    }

    /// <summary>
    ///     Half of the way to the liquidation in percent at the leverage: <c>100 / (2 × leverage)</c> (design.md, decision 9).
    /// </summary>
    public static decimal HalfWayToLiquidation(int leverage)
    {
        return 100m / (2 * leverage);
    }

    /// <summary>
    ///     Half of the way to the liquidation as the page writes it: cut, not rounded, to a tenth, so that a number below it
    ///     is allowed — <c>16.6</c> at 3×, <c>5</c> at 10×.
    /// </summary>
    public static string HalfWayText(int leverage)
    {
        return (decimal.Truncate(HalfWayToLiquidation(leverage) * 10) / 10).ToString("0.#", CultureInfo.InvariantCulture);
    }

    private static string Number(decimal value)
    {
        return decimal.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);
    }
}
