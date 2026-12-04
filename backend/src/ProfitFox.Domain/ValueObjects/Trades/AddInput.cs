using ProfitFox.Domain.Entities.Trades;

namespace ProfitFox.Domain.ValueObjects.Trades;

/// <summary>
///     Everything an add to the position of a trade is counted from, read anew for each count (change add-to-trade, design.md,
///     decision 2): the trade with its numbers and its orders, the settings of the risk module, the sum of the add, the account —
///     null when there is none —, the last price of the exchange, the rules of the pair — null when the exchange does not know
///     it —, the counters of the base and the moment.
/// </summary>
public sealed record AddInput(
    Trade Trade,
    IReadOnlyCollection<TradeOrder> Orders,
    TradeSettings Settings,
    decimal Amount,
    EntryAccount? Account,
    decimal Price,
    PairRules? Rules,
    EntryCounters Counters,
    DateTimeOffset Now);
