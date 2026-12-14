using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Exceptions;
using ProfitFox.Domain.ValueObjects.Lists;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Domain.Repositories;

/// <summary>
///     Where the trades by ideas are kept with their orders and fills (change take-idea-trades, design.md, decision 12). A
///     change is one operation whole in its transaction — the entry, a change of a trade —, not «read, change, save». A
///     change of the trading Worker names it: the transaction first takes the lease of the trader under <c>FOR UPDATE</c> and
///     throws <see cref="LeaseLostException" /> when the Worker does not hold it; the API changes without it.
/// </summary>
public interface ITradeRepository
{
    /// <summary>
    ///     Writes the trade and its entry order in one transaction under the advisory lock of the entry, after the limits are
    ///     counted anew under it: the ban, the number of the trades that hold their pairs, the sum of their amounts and a trade
    ///     on the pair of the account. Nothing is written when one of them refuses.
    /// </summary>
    Task<EntryRefusal?> OpenAsync(Trade trade, TradeOrder entry, int maxOpenTrades, decimal maxTotalAmount, CancellationToken cancellationToken);

    /// <summary>
    ///     The counters of an entry: the trades that hold their pairs, the sum of their amounts, and whether one holds the pair
    ///     on the account.
    /// </summary>
    /// <summary>
    ///     Writes an add to the position of a trade (change add-to-trade, design.md, decision 2): under the lock of the entry the
    ///     emergency stop and the limit of the amount in all trades of <paramref name="maxTotalAmount" /> are checked anew for
    ///     <paramref name="amount" />, then under the lock of the trade <paramref name="add" /> either refuses or puts the add in
    ///     the book, which is written whole. Null book when there is no such trade.
    /// </summary>
    Task<(TradeBook? Book, EntryRefusal? Refusal)> AddAsync(Guid id, decimal amount, decimal maxTotalAmount, Func<TradeBook, EntryRefusal?> add, CancellationToken cancellationToken);

    Task<(int Open, decimal Amount, bool PairTaken)> CountersAsync(Exchange exchange, Guid? accountId, string symbol, CancellationToken cancellationToken);

    Task<Trade?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    ///     Every trade that holds its pair, with its orders.
    /// </summary>
    Task<IReadOnlyList<TradeBook>> HoldingAsync(CancellationToken cancellationToken);

    /// <summary>
    ///     The trades of one exchange that hold their instrument, with their orders (change take-moex-idea-trades, design.md,
    ///     decision 15): each exchange is led by its own loop.
    /// </summary>
    Task<IReadOnlyList<TradeBook>> HoldingAsync(Exchange exchange, CancellationToken cancellationToken);

    /// <summary>
    ///     Every trade that is no longer led — ended, or in «Ошибка» — and still has orders of levels written or sent (change
    ///     add-profit-protection, design.md, decision 7; review of the main session, finding 8), with those orders only.
    /// </summary>
    Task<IReadOnlyList<TradeBook>> UnsettledAsync(Exchange exchange, CancellationToken cancellationToken);

    Task<IReadOnlyList<TradeFill>> FillsAsync(Guid tradeId, CancellationToken cancellationToken);

    /// <summary>
    ///     The trade of <paramref name="id" /> with its orders by their numbers and its fills, read without its lock for the
    ///     feed of its window (change add-trade-events, design.md, decision 3); null when there is no trade.
    /// </summary>
    Task<TradeBook?> BookAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    ///     Changes the trade of <paramref name="id" /> in one transaction: reads it under its lock with its orders and fills,
    ///     gives it to <paramref name="change" /> and writes back the trade, every order and the new fills. A fill is written
    ///     once by its id. <paramref name="change" /> returns false to write nothing. Null when there is no trade.
    /// </summary>
    /// <param name="id">The trade.</param>
    /// <param name="worker">The trading Worker that changes it, or null for the API.</param>
    /// <param name="change">The change.</param>
    /// <param name="probe">The ids of executions to tell in <see cref="TradeBook.Known" /> whether the store keeps them.</param>
    /// <param name="cancellationToken">The request was given up.</param>
    /// <exception cref="LeaseLostException">The Worker does not hold the lease; nothing is written.</exception>
    Task<TradeBook?> ChangeAsync(Guid id, string? worker, Func<TradeBook, bool> change, IReadOnlyCollection<string>? probe, CancellationToken cancellationToken);

    /// <summary>
    ///     Writes the result of the open trades now with the moment, under the lease of the trading Worker.
    /// </summary>
    /// <exception cref="LeaseLostException">The Worker does not hold the lease; nothing is written.</exception>
    Task MarkAsync(string worker, IReadOnlyDictionary<Guid, decimal> unrealised, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>
    ///     The latest trade of each idea of <paramref name="ideaIds" /> that was not cancelled.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, (Guid TradeId, TradeState State)>> ByIdeasAsync(IReadOnlyCollection<Guid> ideaIds, CancellationToken cancellationToken);

    Task<ListPage<TradeListItem>> ListAsync(TradeListQuery query, CancellationToken cancellationToken);

    /// <summary>
    ///     One trade as its row of the list: the outcome of its idea and the orders of its levels (change add-trade-window,
    ///     design.md, decision 5); null when there is no trade of the id.
    /// </summary>
    Task<TradeListItem?> ItemAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    ///     How many trades hold their pairs and how many are closed or cancelled, and over the closed ones the sum of their
    ///     outcomes — net of fees, with funding — and the sum of their fees; over the ones that hold their pairs the sum of
    ///     their results now, as the trading Worker wrote them last.
    /// </summary>
    Task<(int Open, int Closed, decimal Result, decimal Fees, decimal Unrealised)> CountsAsync(Exchange exchange, CancellationToken cancellationToken);

    /// <summary>
    ///     The outcomes of the trades closed from <paramref name="from" />, and the results now of the trades that hold their pairs.
    /// </summary>
    Task<(IReadOnlyList<(DateTimeOffset ClosedAt, decimal Result)> Closed, IReadOnlyList<decimal> Open)> DayAsync(Exchange exchange, DateTimeOffset from, CancellationToken cancellationToken);

    /// <summary>
    ///     Whether a trade of the account holds its pair.
    /// </summary>
    /// <summary>
    ///     Writes a charge of the broker for the carry of a short once (change take-moex-idea-trades, design.md, decision 8);
    ///     false when it was written before by its id or by the account, the moment and the sum.
    /// </summary>
    Task<bool> CarryOnceAsync(string operationId, Guid accountId, decimal amount, DateTimeOffset chargedAt, CancellationToken cancellationToken);

    /// <summary>
    ///     The trades of an exchange with a fill whose fee is still an estimate, with their orders and fills, whatever their
    ///     state (change take-moex-idea-trades, design.md, decision 8): the fee of the broker may come after the close.
    /// </summary>
    Task<IReadOnlyList<TradeBook>> EstimatedAsync(Exchange exchange, CancellationToken cancellationToken);

    /// <summary>
    ///     The numbers of the stop orders at the broker the rows of every trade of the account on the share hold, whatever
    ///     their state (change take-moex-idea-trades, third round of the review, finding A).
    /// </summary>
    Task<IReadOnlySet<string>> StopOrderIdsAsync(Guid accountId, string instrumentUid, CancellationToken cancellationToken);

    Task<bool> HoldsAnyAsync(Guid accountId, CancellationToken cancellationToken);
}
