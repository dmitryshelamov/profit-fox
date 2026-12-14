namespace ProfitFox.Domain.ValueObjects.Trades;

/// <summary>
///     The fee of an order the broker told after its fills (change take-moex-idea-trades, design.md, decision 8): the fee of
///     the whole order so far — the broker counts it up —, or the fee an operation of the account carries. A zero is a fact
///     only when <see cref="Confirmed" />: a zero of the state of an order is the same as a fee not come yet.
/// </summary>
/// <param name="Symbol">The <c>uid</c> of the share, as the broker names it.</param>
/// <param name="OrderLinkId">The key of the request of the order, as the bench sent it.</param>
/// <param name="Fee">The fee of the whole order, in roubles.</param>
/// <param name="Confirmed">Whether the fee is a fact even when it is zero: told by an operation of the account.</param>
public sealed record ExchangeFeeUpdate(string Symbol, string OrderLinkId, decimal Fee, bool Confirmed = false) : ExchangeMessage(Symbol);
