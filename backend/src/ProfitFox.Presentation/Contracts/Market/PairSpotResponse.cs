using System.Text.Json.Serialization;

namespace ProfitFox.Presentation.Contracts.Market;

/// <summary>
///     The tab «Спот и монета» of a pair (change redesign-pair-page, spec pair-spot «Спот в ответе API»): the symbol of the
///     spot pair, null without one; the basis, a fraction, on the closes of the minute <see cref="BasisMinute" /> in
///     milliseconds; the turnovers of 24 hours of the contract and of the spot in USDT; the net buys of 1, 4 and 24 hours
///     with who leads the price (<c>bothBuy</c>, <c>bothSell</c>, <c>futuresBuySpotSells</c>, <c>spotBuysFuturesSells</c>);
///     the open interest of the coin by its contracts, in coins of <see cref="Coin" /> — that of the spot, without the
///     multiplier of a contract of 1000 coins. The spread of the book of the spot and of the contract, fractions of the
///     mid, the sums of their bids and asks within 1 % of the mid in USDT and the reach of a book that does not reach 1 %
///     on a side, a fraction of the mid (change add-pair-order-book, spec pair-spot «Спред и глубина в ответе спота»). An
///     empty value comes as null, not left out; <see cref="Loading" />
///     while a read still loads, with what came.
/// </summary>
public sealed record PairSpotResponse(
    string Symbol,
    bool Loading,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? SpotSymbol,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Basis,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? BasisMinute,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? ContractTurnover,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? SpotTurnover,
    IReadOnlyList<SpotPeriodResponse> Periods,
    IReadOnlyList<CoinInterestResponse> Interest,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Coin,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? SpotSpread,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? SpotDepth,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? SpotReach,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? ContractSpread,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? ContractDepth,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? ContractReach);

/// <summary>
///     The net buys of a period of <see cref="Minutes" /> in USDT, of the contract and of the spot, their changes to the period
///     before it, fractions, and who leads the price.
/// </summary>
public sealed record SpotPeriodResponse(
    int Minutes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? ContractNetBuys,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? ContractChange,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? SpotNetBuys,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? SpotChange,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Leader);

/// <summary>
///     The open interest of a contract of the coin, quoted in <see cref="Quote" />: in coins, in dollars and its share of the
///     sum, null with one contract.
/// </summary>
public sealed record CoinInterestResponse(
    string Symbol,
    string Quote,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Coins,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Usd,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Share);
