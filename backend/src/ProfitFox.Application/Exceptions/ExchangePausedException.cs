namespace ProfitFox.Application.Exceptions;

/// <summary>
///     A call of the broker the limiter of the requests did not let go now (change take-moex-idea-trades, design.md, decision
///     15): over the budget of its group of methods within a minute, or within the pause the broker asked for. The call does
///     not wait inside the tick: the caller puts its work off until <see cref="RetryAt" />.
/// </summary>
public sealed class ExchangePausedException(DateTimeOffset retryAt, string group)
    : ExchangeException($"Т-Инвест ограничил запросы: группа {group}, повторите после {retryAt:HH:mm:ss} UTC")
{
    /// <summary>
    ///     When the call may go again.
    /// </summary>
    public DateTimeOffset RetryAt { get; } = retryAt;

    /// <summary>
    ///     The group of the methods of the broker whose budget is spent: Users, MarketData, Operations or Orders.
    /// </summary>
    public string Group { get; } = group;
}
