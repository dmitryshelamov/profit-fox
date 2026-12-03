using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Domain.ValueObjects.Trades;

/// <summary>
///     The count of an entry (change take-idea-trades, design.md, decision 7; spec idea-trades «Расчёт перед входом»): the side,
///     the price now, the amount and the leverage, the quantity on the step of the pair, the value of the position and its
///     margin; the entry, stop and target of the idea; the stop of the trade, where it comes from and the price at the limit,
///     the target; their distances from the price now as signed fractions; the loss at the stop and the profit at the target
///     with the fees, in USDT; the estimated price of the liquidation; the free money needed; the end; and every check in
///     its order; and the plan of the protection of the profit, which adds no check (change add-profit-protection). The stop is null only when neither the idea nor the limit gives one.
///     An entry by hand (change add-manual-trades, design.md, decision 3) has no entry and target of an idea, its typed stop
///     in <see cref="IdeaStop" />, and its end typed or none.
/// </summary>
public sealed record EntryCalculation(
    TradeSide Side,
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
    StopSource? StopSource,
    decimal? LimitStop,
    decimal? StopDistance,
    decimal? Target,
    decimal? TargetDistance,
    decimal? LossAtStop,
    decimal? ProfitAtTarget,
    decimal Liquidation,
    decimal Needed,
    DateTimeOffset? Until,
    IReadOnlyList<EntryCheck> Checks,
    EntryProfitPlan Profit)
{
    public bool Passed => Checks.All(check => check.Passed);

    /// <summary>
    ///     The currency of the amounts: <c>USDT</c>, or <c>RUB</c> for a share (change take-moex-idea-trades).
    /// </summary>
    public string Currency { get; init; } = "USDT";

    /// <summary>
    ///     The whole lots of a share and the shares in a lot; null on Bybit.
    /// </summary>
    public long? Lots { get; init; }

    public decimal? Lot { get; init; }

    /// <summary>
    ///     The trading time left until the end of the idea of a share; null on Bybit.
    /// </summary>
    public TimeSpan? TradingLeft { get; init; }

    /// <summary>
    ///     Whether <see cref="Until" /> is known: false for a share whose end falls past the days the calendar knows (spec
    ///     idea-trades «Конец срока ещё неизвестен»); the end shown is then a guess and the trading time left is told.
    /// </summary>
    public bool UntilKnown { get; init; } = true;

    /// <summary>
    ///     When the main session opens next, for a share outside it; null when it is open or the calendar does not know.
    /// </summary>
    public DateTimeOffset? Opens { get; init; }
}
