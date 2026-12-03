namespace ProfitFox.Domain.ValueObjects.Lists;

/// <summary>
///     A page of the trades (change take-idea-trades, design.md, decision 13): the open ones — every state that holds its pair —
///     or the closed and cancelled ones, sorted by a field of <see cref="Services.Lists.ListFields.Trades" />; only those of the
///     pair <paramref name="Symbol" /> when it is given (change add-manual-trades, design.md, decision 5).
/// </summary>
public sealed record TradeListQuery(bool Open, ListOrder Order, string? Symbol = null);
