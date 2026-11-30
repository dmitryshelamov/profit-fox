namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     A day of the schedule of an exchange (spec trading-calendar «Расписание основной сессии»): its date in Moscow and its
///     main session, or null when the day has none — a day off, or a day with only the weekend session.
/// </summary>
public sealed record TradingDay(DateOnly Date, MainSession? Session);
