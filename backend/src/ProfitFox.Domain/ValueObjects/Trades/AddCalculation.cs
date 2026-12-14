using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Domain.ValueObjects.Trades;

/// <summary>
///     The count of an add to the position of a trade (change add-to-trade, design.md, decision 2; spec idea-trades «Расчёт
///     добавки»): the side, the price now, the sum and the leverage of the trade, the quantity on the step of the pair, its value
///     and margin; the amount of the trade before and after; the mean price of the entry now and as expected after; the stop now
///     and after the add with where each comes from and the limit it is counted by; the loss at the stop after the add for
///     the whole position before the fees and with them; the profit at the target with the fees; the estimated price of the
///     liquidation; the free money the add needs; how much the limit of the amount of a trade still lets add; the levels of
///     the plan not filled yet, before and after; and every check in its order.
/// </summary>
public sealed record AddCalculation(
    TradeSide Side,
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
    StopSource StopSourceBefore,
    decimal StopAfter,
    StopSource StopSourceAfter,
    decimal? LossLimit,
    decimal? LossAtStopGross,
    decimal? LossAtStop,
    decimal? Target,
    decimal? ProfitAtTarget,
    decimal Liquidation,
    decimal Needed,
    decimal? AmountLeft,
    IReadOnlyList<AddLevel> Levels,
    IReadOnlyList<EntryCheck> Checks)
{
    public bool Passed => Checks.All(check => check.Passed);
}

/// <summary>
///     A level of the plan of a trade that has not filled, as it stands before an add and as it would stand after it (change
///     add-to-trade, design.md, decision 5): its number and trigger in percent, its price and quantity now — null when not
///     counted yet — and after.
/// </summary>
public sealed record AddLevel(int Level, decimal Trigger, decimal? PriceBefore, decimal? QuantityBefore, decimal PriceAfter, decimal QuantityAfter);
