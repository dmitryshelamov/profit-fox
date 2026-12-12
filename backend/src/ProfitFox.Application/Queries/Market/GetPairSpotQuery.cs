using MediatR;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The tab «Спот и монета» of a pair (change redesign-pair-page, spec pair-spot «Спот в ответе API»): one answer.
/// </summary>
public sealed record GetPairSpotQuery(string Symbol) : IRequest<PairSpotInternal?>;

/// <summary>
///     Who leads the price by the signs of the net buys of the contract and of the spot over a period (spec pair-spot «Кто
///     ведёт цену»).
/// </summary>
public enum SpotLeader
{
    /// <summary>
    ///     Both above zero: «покупают оба рынка».
    /// </summary>
    BothBuy,

    /// <summary>
    ///     Both below zero: «продают оба рынка».
    /// </summary>
    BothSell,

    /// <summary>
    ///     The contract above zero, the spot below: «покупает фьючерс, спот продаёт».
    /// </summary>
    FuturesBuySpotSells,

    /// <summary>
    ///     The spot above zero, the contract below: «покупает спот, фьючерс продаёт».
    /// </summary>
    SpotBuysFuturesSells
}

/// <summary>
///     The spot of a pair: the symbol of its spot pair, null without one; the basis of the closes of the last common closed
///     minute and that minute, null when the last minute of one of the markets is older than 5 minutes; the turnovers of 24
///     hours in USDT; the net buys of eleven periods from 5 minutes to a year with their changes; the open interest of the
///     coin by its contracts in USDT and USDC.
///     <see cref="Loading" /> while a read of the service still loads: what came is there. Null for a pair outside the set.
/// </summary>
public sealed record PairSpotInternal(
    bool Loading,
    string? SpotSymbol,
    decimal? Basis,
    DateTimeOffset? BasisMinute,
    decimal? ContractTurnover,
    decimal? SpotTurnover,
    IReadOnlyList<SpotPeriodInternal> Periods,
    IReadOnlyList<CoinInterestInternal> Interest)
{
    /// <summary>
    ///     The coin the amounts of coins are in: that of the spot, without the multiplier of a contract of 1000 coins (review of
    ///     group 9); the base coin of the contract without a spot pair.
    /// </summary>
    public string? Coin { get; init; }

    /// <summary>
    ///     The spread and the depth of 1 % of the books of the spot and of the contract (change add-pair-order-book, spec
    ///     pair-spot «Спред и глубина в ответе спота»), read apart and not older than 15 seconds.
    /// </summary>
    public SpotBooks Books { get; init; } = SpotBooks.None;
}

/// <summary>
///     The spreads of the books of the spot and of the contract as fractions of the mid, the sums of their bids and asks no
///     farther than 1 % from the mid in USDT, and the reach of a book — a fraction of the mid — that does not reach 1 % on a
///     side, its depth null then. A book that did not come has all three null.
/// </summary>
public sealed record SpotBooks(decimal? SpotSpread, decimal? SpotDepth, decimal? SpotReach, decimal? ContractSpread, decimal? ContractDepth, decimal? ContractReach)
{
    /// <summary>
    ///     No book.
    /// </summary>
    public static readonly SpotBooks None = new SpotBooks(null, null, null, null, null, null);

    /// <summary>
    ///     Whether a book was not read for a failure or for the time of its step: such an answer is kept briefly.
    /// </summary>
    public bool Failed { get; init; }
}

/// <summary>
///     The net buys of a period of <see cref="Minutes" /> in USDT, of the contract and of the spot, their changes to the
///     period before it — the difference over the size of the one before, a fraction (spec «Изменение чистых покупок») —, and
///     who leads the price.
/// </summary>
public sealed record SpotPeriodInternal(int Minutes, decimal? ContractNetBuys, decimal? ContractChange, decimal? SpotNetBuys, decimal? SpotChange, SpotLeader? Leader);

/// <summary>
///     The open interest of a contract of the coin: in coins, in dollars and its share of the sum, null with one contract.
/// </summary>
public sealed record CoinInterestInternal(string Symbol, string Quote, decimal? Coins, decimal? Usd, decimal? Share);
