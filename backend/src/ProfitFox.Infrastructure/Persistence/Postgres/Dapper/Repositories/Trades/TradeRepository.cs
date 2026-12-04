using System.Data;

using Dapper;

using Npgsql;

using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Lists;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Trades;

/// <summary>
///     The trades in <c>trades</c>, <c>trade_orders</c> and <c>trade_fills</c> (change take-idea-trades, design.md,
///     decisions 1, 2, 7 and 12). The entry writes the trade with its order under the advisory lock of the entry, the limits
///     counted anew under it; a change reads the trade under its lock and writes it back whole; a change of the trading Worker
///     first passes the fence of its lease.
/// </summary>
internal sealed class TradeRepository(NpgsqlDataSource database) : ITradeRepository
{
    private const string UniqueViolation = "23505";
    private const string HoldingIndex = "trades_holding_ux";

    public async Task<EntryRefusal?> OpenAsync(Trade trade, TradeOrder entry, int maxOpenTrades, decimal maxTotalAmount, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(@Key)", new { Key = TraderFence.EntryLock }, transaction, cancellationToken: cancellationToken));
        if (await connection.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS (SELECT 1 FROM trade_halt WHERE id = @Id AND halted_at IS NOT NULL)", new { Id = TradeHaltRepository.Id(trade.Exchange) }, transaction, cancellationToken: cancellationToken)))
        {
            return new EntryRefusal(new EntryCheck("halt", false, "Вход запрещён стоп-краном"));
        }

        (int open, decimal amount, bool taken) = await Counters(connection, transaction, trade.Exchange, trade.AccountId, trade.Symbol, cancellationToken);
        if (taken)
        {
            return new EntryRefusal(new EntryCheck("pairTrade", false, "По паре уже есть сделка"));
        }

        if (open >= maxOpenTrades)
        {
            return new EntryRefusal(new EntryCheck("open", false, $"Открыто {open} сделок из {maxOpenTrades}"));
        }

        if (amount + trade.Amount > maxTotalAmount)
        {
            return new EntryRefusal(new EntryCheck("total", false, $"В сделках было бы {TradeTexts.Money(amount + trade.Amount)} {TradeTexts.Currency(trade.Currency)} при пределе {TradeTexts.Money(maxTotalAmount)}"));
        }

        try
        {
            await connection.ExecuteAsync(new CommandDefinition(TradeRows.InsertTrade, TradeRows.Insert(trade), transaction, cancellationToken: cancellationToken));
        }
        catch (PostgresException exception) when (exception.SqlState == UniqueViolation && exception.ConstraintName == HoldingIndex)
        {
            return new EntryRefusal(new EntryCheck("pairTrade", false, "По паре уже есть сделка"));
        }

        await connection.ExecuteAsync(new CommandDefinition(TradeRows.UpsertOrder, TradeRows.Of(entry), transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    public async Task<(TradeBook? Book, EntryRefusal? Refusal)> AddAsync(Guid id, decimal amount, decimal maxTotalAmount, Func<TradeBook, EntryRefusal?> add, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);
        // The lock of the entry first, as the entry takes it: the limit of the amount in all trades counts this add with any
        // entry or add written at the same time (change add-to-trade, design.md, decision 2).
        await connection.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(@Key)", new { Key = TraderFence.EntryLock }, transaction, cancellationToken: cancellationToken));
        TradeBook? book = await Read(connection, transaction, id, true, null, cancellationToken);
        if (book is null)
        {
            return (null, null);
        }

        Trade trade = book.Trade;
        if (await connection.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS (SELECT 1 FROM trade_halt WHERE id = @Id AND halted_at IS NOT NULL)", new { Id = TradeHaltRepository.Id(trade.Exchange) }, transaction, cancellationToken: cancellationToken)))
        {
            return (book, new EntryRefusal(new EntryCheck("halt", false, "Добавка запрещена стоп-краном")));
        }

        (_, decimal total, _) = await Counters(connection, transaction, trade.Exchange, trade.AccountId, trade.Symbol, cancellationToken);
        if (total + amount > maxTotalAmount)
        {
            return (book, new EntryRefusal(new EntryCheck("total", false, $"В сделках было бы {TradeTexts.Money(total + amount)} USDT при пределе {TradeTexts.Money(maxTotalAmount)}")));
        }

        if (add(book) is { } refusal)
        {
            return (book, refusal);
        }

        await connection.ExecuteAsync(new CommandDefinition(TradeRows.UpdateTrade, TradeRows.Update(book.Trade), transaction, cancellationToken: cancellationToken));
        await connection.ExecuteAsync(new CommandDefinition(TradeRows.UpsertOrder, book.Orders.Select(TradeRows.Of).ToArray(), transaction, cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return (book, null);
    }

    public async Task<(int Open, decimal Amount, bool PairTaken)> CountersAsync(Exchange exchange, Guid? accountId, string symbol, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        return await Counters(connection, null, exchange, accountId, symbol, cancellationToken);
    }

    public async Task<Trade?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        TradeRows.TradeRow? row = await connection.QuerySingleOrDefaultAsync<TradeRows.TradeRow>(new CommandDefinition(
            $"SELECT {TradeRows.TradeColumns} FROM trades t WHERE t.id = @Id",
            new { Id = id },
            cancellationToken: cancellationToken));
        return row?.ToDomain();
    }

    public Task<IReadOnlyList<TradeBook>> HoldingAsync(CancellationToken cancellationToken)
    {
        return Holding(null, cancellationToken);
    }

    public Task<IReadOnlyList<TradeBook>> HoldingAsync(Exchange exchange, CancellationToken cancellationToken)
    {
        return Holding(exchange, cancellationToken);
    }

    private async Task<IReadOnlyList<TradeBook>> Holding(Exchange? exchange, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        List<Trade> trades = [.. (await connection.QueryAsync<TradeRows.TradeRow>(new CommandDefinition(
            $"SELECT {TradeRows.TradeColumns} FROM trades t WHERE t.state IN {TradeRows.Holding} AND (@Exchange::text IS NULL OR t.exchange = @Exchange) ORDER BY t.created_at, t.id",
            new { Exchange = exchange is { } known ? Exchanges.Name(known) : null },
            cancellationToken: cancellationToken))).Select(row => row.ToDomain())];
        ILookup<Guid, TradeOrder> orders = (await connection.QueryAsync<TradeRows.OrderRow>(new CommandDefinition(
                $"SELECT {TradeRows.OrderColumns} FROM trade_orders WHERE trade_id = ANY(@Ids) ORDER BY trade_id, number",
                new { Ids = trades.Select(trade => trade.Id).ToArray() },
                cancellationToken: cancellationToken)))
            .Select(row => row.ToDomain())
            .ToLookup(order => order.TradeId);
        return [.. trades.Select(trade => new TradeBook(trade, [.. orders[trade.Id]], [], new HashSet<string>()))];
    }

    public async Task<IReadOnlyList<TradeBook>> UnsettledAsync(Exchange exchange, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        // The orders of the levels on Bybit, the stop orders of the broker for a share (change take-moex-idea-trades, design.md,
        // decision 6).
        List<TradeRows.OrderRow> orders = [.. await connection.QueryAsync<TradeRows.OrderRow>(new CommandDefinition(
            $"""
             SELECT {TradeRows.OrderColumns} FROM trade_orders o
             WHERE o.purpose IN ('milestone', 'stop', 'target') AND o.status IN ('pending', 'sent')
               AND EXISTS (SELECT 1 FROM trades t WHERE t.id = o.trade_id AND t.exchange = @Exchange AND t.state NOT IN ('pending', 'open', 'closing'))
             ORDER BY o.trade_id, o.number
             """,
            new { Exchange = Exchanges.Name(exchange) },
            cancellationToken: cancellationToken))];
        if (orders.Count == 0)
        {
            return [];
        }

        ILookup<Guid, TradeOrder> byTrade = orders.Select(row => row.ToDomain()).ToLookup(order => order.TradeId);
        IEnumerable<TradeRows.TradeRow> trades = await connection.QueryAsync<TradeRows.TradeRow>(new CommandDefinition(
            $"SELECT {TradeRows.TradeColumns} FROM trades t WHERE t.id = ANY(@Ids) ORDER BY t.created_at, t.id",
            new { Ids = byTrade.Select(group => group.Key).ToArray() },
            cancellationToken: cancellationToken));
        return [.. trades.Select(row => row.ToDomain()).Select(trade => new TradeBook(trade, [.. byTrade[trade.Id]], [], new HashSet<string>()))];
    }

    public async Task<IReadOnlyList<TradeFill>> FillsAsync(Guid tradeId, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        return [.. (await connection.QueryAsync<TradeRows.FillRow>(new CommandDefinition(
            $"SELECT {TradeRows.FillColumns} FROM trade_fills WHERE trade_id = @Id ORDER BY time, exec_id",
            new { Id = tradeId },
            cancellationToken: cancellationToken))).Select(row => row.ToDomain())];
    }

    public async Task<TradeBook?> BookAsync(Guid id, CancellationToken cancellationToken)
    {
        // One snapshot without the lock: the trade, its orders and its fills of one moment, and a change does not wait for it.
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        TradeBook? book = await Read(connection, transaction, id, false, null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return book;
    }

    public async Task<TradeBook?> ChangeAsync(Guid id, string? worker, Func<TradeBook, bool> change, IReadOnlyCollection<string>? probe, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);
        await TraderFence.CheckAsync(connection, transaction, worker, cancellationToken);
        TradeBook? book = await Read(connection, transaction, id, true, probe, cancellationToken);
        if (book is null)
        {
            return null;
        }

        HashSet<string> before = [.. book.Fills.Select(fill => fill.ExecId)];
        Dictionary<string, (decimal Fee, FillFeeState State)> fees = book.Fills.ToDictionary(fill => fill.ExecId, fill => (fill.Fee, fill.FeeState), StringComparer.Ordinal);
        if (!change(book))
        {
            return book;
        }

        await connection.ExecuteAsync(new CommandDefinition(TradeRows.UpdateTrade, TradeRows.Update(book.Trade), transaction, cancellationToken: cancellationToken));
        if (book.Orders.Count > 0)
        {
            await connection.ExecuteAsync(new CommandDefinition(TradeRows.UpsertOrder, book.Orders.Select(TradeRows.Of).ToArray(), transaction, cancellationToken: cancellationToken));
        }

        TradeFill[] added = [.. book.Fills.Where(fill => !before.Contains(fill.ExecId))];
        if (added.Length > 0)
        {
            await connection.ExecuteAsync(new CommandDefinition(TradeRows.InsertFill, added.Select(TradeRows.Of).ToArray(), transaction, cancellationToken: cancellationToken));
        }

        // A fee of the broker that came after its fill (change take-moex-idea-trades, design.md, decision 8); the fills of
        // Bybit never change.
        TradeFill[] repriced = [.. book.Fills.Where(fill => fees.TryGetValue(fill.ExecId, out (decimal Fee, FillFeeState State) was) && (was.Fee != fill.Fee || was.State != fill.FeeState))];
        if (repriced.Length > 0)
        {
            await connection.ExecuteAsync(new CommandDefinition(
                TradeRows.UpdateFillFee,
                repriced.Select(fill => new { fill.ExecId, fill.Fee, FeeState = TradeRows.FeeName(fill.FeeState) }).ToArray(),
                transaction,
                cancellationToken: cancellationToken));
        }

        await transaction.CommitAsync(cancellationToken);
        return book;
    }

    public async Task MarkAsync(string worker, IReadOnlyDictionary<Guid, decimal> unrealised, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);
        await TraderFence.CheckAsync(connection, transaction, worker, cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            $"UPDATE trades SET unrealised = @Unrealised, marked_at = @At WHERE id = @Id AND state IN {TradeRows.Holding}",
            unrealised.Select(pair => new { Id = pair.Key, Unrealised = pair.Value, At = at }).ToArray(),
            transaction,
            cancellationToken: cancellationToken));
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, (Guid TradeId, TradeState State)>> ByIdeasAsync(IReadOnlyCollection<Guid> ideaIds, CancellationToken cancellationToken)
    {
        if (ideaIds.Count == 0)
        {
            return new Dictionary<Guid, (Guid, TradeState)>();
        }

        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        IEnumerable<(Guid IdeaId, Guid Id, string State)> rows = await connection.QueryAsync<(Guid, Guid, string)>(new CommandDefinition(
            "SELECT DISTINCT ON (idea_id) idea_id, id, state FROM trades WHERE idea_id = ANY(@Ids) AND state <> 'cancelled' ORDER BY idea_id, created_at DESC",
            new { Ids = ideaIds.ToArray() },
            cancellationToken: cancellationToken));
        return rows.ToDictionary(row => row.IdeaId, row => (row.Id, TradeNames.State(row.State)));
    }

    public async Task<ListPage<TradeListItem>> ListAsync(TradeListQuery query, CancellationToken cancellationToken)
    {
        // The trades of one pair when it is given (change add-manual-trades, design.md, decision 5); the empty fields of a trade
        // by hand — its strategy, its end — go last whichever way the list is sorted.
        string where = (query.Open ? $"t.state IN {TradeRows.Holding}" : "t.state IN ('closed', 'cancelled')") + " AND (@Symbol::text IS NULL OR t.symbol = @Symbol)";
        string order = $"{Column(query.Order.Sort)} {(query.Order.Descending ? "DESC" : "ASC")} NULLS LAST, t.created_at DESC, t.id";
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        int total = await connection.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT count(*) FROM trades t WHERE {where}", new { query.Symbol }, cancellationToken: cancellationToken));
        IEnumerable<TradeRows.TradeRow> rows = await connection.QueryAsync<TradeRows.TradeRow>(new CommandDefinition(
            $"""
             SELECT {TradeRows.TradeColumns}, i.result AS "IdeaResult",
                    (SELECT mp.name FROM market_pairs mp WHERE mp.symbol = t.symbol AND mp.exchange = t.exchange LIMIT 1) AS "Company",
                    EXISTS (SELECT 1 FROM trade_fills f WHERE f.trade_id = t.id AND f.fee_state = 'estimated') AS "FeeEstimated",
                    EXISTS (SELECT 1 FROM trade_fills f WHERE f.trade_id = t.id AND f.fee_state = 'unconfirmed') AS "FeeUnconfirmed"
             FROM trades t LEFT JOIN ideas i ON i.id = t.idea_id AND i.state = 'closed'
             WHERE {where}
             ORDER BY {order}
             LIMIT @Limit OFFSET @Offset
             """,
            new { Limit = query.Order.PageSize, query.Order.Offset, query.Symbol },
            cancellationToken: cancellationToken));
        List<TradeRows.TradeRow> page = [.. rows];
        return new ListPage<TradeListItem>(await Items(connection, page, cancellationToken), total, query.Order.Page, query.Order.PageSize);
    }

    public async Task<TradeListItem?> ItemAsync(Guid id, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        TradeRows.TradeRow? row = await connection.QuerySingleOrDefaultAsync<TradeRows.TradeRow>(new CommandDefinition(
            $"""
             SELECT {TradeRows.TradeColumns}, i.result AS "IdeaResult",
                    (SELECT mp.name FROM market_pairs mp WHERE mp.symbol = t.symbol AND mp.exchange = t.exchange LIMIT 1) AS "Company",
                    EXISTS (SELECT 1 FROM trade_fills f WHERE f.trade_id = t.id AND f.fee_state = 'estimated') AS "FeeEstimated",
                    EXISTS (SELECT 1 FROM trade_fills f WHERE f.trade_id = t.id AND f.fee_state = 'unconfirmed') AS "FeeUnconfirmed"
             FROM trades t LEFT JOIN ideas i ON i.id = t.idea_id AND i.state = 'closed'
             WHERE t.id = @Id
             """,
            new { Id = id },
            cancellationToken: cancellationToken));
        return row is null ? null : (await Items(connection, [row], cancellationToken))[0];
    }

    public async Task<(int Open, int Closed, decimal Result, decimal Fees, decimal Unrealised)> CountsAsync(Exchange exchange, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        return await connection.QuerySingleAsync<(int, int, decimal, decimal, decimal)>(new CommandDefinition(
            $"""
             SELECT count(*) FILTER (WHERE state IN {TradeRows.Holding})::int, count(*) FILTER (WHERE state IN ('closed', 'cancelled'))::int,
                    coalesce(sum(result) FILTER (WHERE state = 'closed'), 0), coalesce(sum(fees) FILTER (WHERE state = 'closed'), 0),
                    coalesce(sum(unrealised) FILTER (WHERE state IN {TradeRows.Holding}), 0)
             FROM trades WHERE exchange = @Exchange
             """,
            new { Exchange = Exchanges.Name(exchange) },
            cancellationToken: cancellationToken));
    }

    public async Task<(IReadOnlyList<(DateTimeOffset ClosedAt, decimal Result)> Closed, IReadOnlyList<decimal> Open)> DayAsync(Exchange exchange, DateTimeOffset from, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        IEnumerable<(DateTimeOffset, decimal)> closed = await connection.QueryAsync<(DateTimeOffset, decimal)>(new CommandDefinition(
            "SELECT closed_at, result FROM trades WHERE state = 'closed' AND result IS NOT NULL AND closed_at >= @From AND exchange = @Exchange",
            new { From = from, Exchange = Exchanges.Name(exchange) },
            cancellationToken: cancellationToken));
        IEnumerable<decimal> open = await connection.QueryAsync<decimal>(new CommandDefinition(
            $"SELECT unrealised FROM trades WHERE state IN {TradeRows.Holding} AND unrealised IS NOT NULL AND exchange = @Exchange",
            new { Exchange = Exchanges.Name(exchange) },
            cancellationToken: cancellationToken));
        return ([.. closed], [.. open]);
    }

    public async Task<bool> CarryOnceAsync(string operationId, Guid accountId, decimal amount, DateTimeOffset chargedAt, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        // Once by the id of the operation, and once more by the account, the moment and the sum: the broker may change the id
        // (change take-moex-idea-trades, design.md, decision 8).
        int written = await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO trade_carry (operation_id, account_id, amount, charged_at) VALUES (@Id, @Account, @Amount, @At)
            ON CONFLICT DO NOTHING
            """,
            new { Id = operationId, Account = accountId, Amount = amount, At = chargedAt },
            cancellationToken: cancellationToken));
        return written == 1;
    }

    public async Task<IReadOnlyList<TradeBook>> EstimatedAsync(Exchange exchange, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        List<Trade> found = [.. (await connection.QueryAsync<TradeRows.TradeRow>(new CommandDefinition(
            $"""
             SELECT {TradeRows.TradeColumns} FROM trades t
             WHERE t.exchange = @Exchange AND EXISTS (SELECT 1 FROM trade_fills f WHERE f.trade_id = t.id AND f.fee_state = 'estimated')
             ORDER BY t.created_at, t.id
             """,
            new { Exchange = Exchanges.Name(exchange) },
            cancellationToken: cancellationToken))).Select(row => row.ToDomain())];
        if (found.Count == 0)
        {
            return [];
        }

        Guid[] ids = [.. found.Select(trade => trade.Id)];
        ILookup<Guid, TradeOrder> orders = (await connection.QueryAsync<TradeRows.OrderRow>(new CommandDefinition(
                $"SELECT {TradeRows.OrderColumns} FROM trade_orders WHERE trade_id = ANY(@Ids) ORDER BY trade_id, number",
                new { Ids = ids },
                cancellationToken: cancellationToken)))
            .Select(row => row.ToDomain())
            .ToLookup(order => order.TradeId);
        ILookup<Guid, TradeFill> fills = (await connection.QueryAsync<TradeRows.FillRow>(new CommandDefinition(
                $"SELECT {TradeRows.FillColumns} FROM trade_fills WHERE trade_id = ANY(@Ids) ORDER BY time, exec_id",
                new { Ids = ids },
                cancellationToken: cancellationToken)))
            .Select(row => row.ToDomain())
            .ToLookup(fill => fill.TradeId);
        return [.. found.Select(trade => new TradeBook(trade, [.. orders[trade.Id]], [.. fills[trade.Id]], new HashSet<string>()))];
    }

    public async Task<IReadOnlySet<string>> StopOrderIdsAsync(Guid accountId, string instrumentUid, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        IEnumerable<string> ids = await connection.QueryAsync<string>(new CommandDefinition(
            """
            SELECT o.exchange_order_id FROM trade_orders o JOIN trades t ON t.id = o.trade_id
            WHERE t.account_id = @Account AND t.instrument_uid = @Uid AND o.purpose IN ('stop', 'target') AND o.exchange_order_id IS NOT NULL
            """,
            new { Account = accountId, Uid = instrumentUid },
            cancellationToken: cancellationToken));
        return new HashSet<string>(ids, StringComparer.Ordinal);
    }

    public async Task<bool> HoldsAnyAsync(Guid accountId, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            $"SELECT EXISTS (SELECT 1 FROM trades WHERE account_id = @Id AND state IN {TradeRows.Holding})",
            new { Id = accountId },
            cancellationToken: cancellationToken));
    }

    // The trade with its orders by their numbers and its fills, under its lock for a change; the ids of the executions of the
    // probe the store keeps for any trade.
    private static async Task<TradeBook?> Read(NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid id, bool locked, IReadOnlyCollection<string>? probe, CancellationToken cancellationToken)
    {
        TradeRows.TradeRow? row = await connection.QuerySingleOrDefaultAsync<TradeRows.TradeRow>(new CommandDefinition(
            $"SELECT {TradeRows.TradeColumns} FROM trades t WHERE t.id = @Id{(locked ? " FOR UPDATE" : "")}",
            new { Id = id },
            transaction,
            cancellationToken: cancellationToken));
        if (row is null)
        {
            return null;
        }

        List<TradeOrder> orders = [.. (await connection.QueryAsync<TradeRows.OrderRow>(new CommandDefinition(
            $"SELECT {TradeRows.OrderColumns} FROM trade_orders WHERE trade_id = @Id ORDER BY number",
            new { Id = id },
            transaction,
            cancellationToken: cancellationToken))).Select(order => order.ToDomain())];
        List<TradeFill> fills = [.. (await connection.QueryAsync<TradeRows.FillRow>(new CommandDefinition(
            $"SELECT {TradeRows.FillColumns} FROM trade_fills WHERE trade_id = @Id ORDER BY time, exec_id",
            new { Id = id },
            transaction,
            cancellationToken: cancellationToken))).Select(fill => fill.ToDomain())];
        HashSet<string> known = probe is { Count: > 0 }
            ? [.. await connection.QueryAsync<string>(new CommandDefinition(
                "SELECT exec_id FROM trade_fills WHERE exec_id = ANY(@Ids)",
                new { Ids = probe.ToArray() },
                transaction,
                cancellationToken: cancellationToken))]
            : [];
        return new TradeBook(row.ToDomain(), orders, fills, known);
    }

    // The rows with the orders of the levels of their trades (change add-profit-protection): a trade without a plan has none.
    private static async Task<List<TradeListItem>> Items(NpgsqlConnection connection, IReadOnlyList<TradeRows.TradeRow> rows, CancellationToken cancellationToken)
    {
        // The stop orders and the close not sent of a trade on a share too (change take-moex-idea-trades, design.md, decision 12),
        // and the adds of a trade on Bybit (change add-to-trade).
        ILookup<Guid, TradeOrder> orders = (await connection.QueryAsync<TradeRows.OrderRow>(new CommandDefinition(
                $"SELECT {TradeRows.OrderColumns} FROM trade_orders WHERE trade_id = ANY(@Ids) AND (purpose IN ('milestone', 'stop', 'target', 'add') OR purpose = 'close' AND status = 'pending') ORDER BY trade_id, number",
                new { Ids = rows.Select(row => row.Id).ToArray() },
                cancellationToken: cancellationToken)))
            .Select(row => row.ToDomain())
            .ToLookup(order => order.TradeId);
        return [.. rows.Select(row => new TradeListItem(row.ToDomain(), row.IdeaResult)
        {
            Milestones = [.. orders[row.Id].Where(order => order.Purpose == TradeOrderPurpose.Milestone)],
            StopOrders = [.. orders[row.Id].Where(order => order.Purpose is TradeOrderPurpose.Stop or TradeOrderPurpose.Target)],
            Close = orders[row.Id].LastOrDefault(order => order.Purpose == TradeOrderPurpose.Close),
            Adds = [.. orders[row.Id].Where(order => order.Purpose == TradeOrderPurpose.Add)],
            Company = row.Company,
            FeeEstimated = row.FeeEstimated,
            FeeUnconfirmed = row.FeeUnconfirmed
        })];
    }

    // The counters of one exchange (change take-moex-idea-trades, design.md, decision 9): the limits of a set count the trades
    // of its exchange only.
    private static async Task<(int Open, decimal Amount, bool PairTaken)> Counters(NpgsqlConnection connection, NpgsqlTransaction? transaction, Exchange exchange, Guid? accountId, string symbol, CancellationToken cancellationToken)
    {
        return await connection.QuerySingleAsync<(int, decimal, bool)>(new CommandDefinition(
            $"""
             SELECT count(*)::int, coalesce(sum(amount + added_amount), 0), coalesce(bool_or(account_id = @Account AND symbol = @Symbol), false)
             FROM trades WHERE state IN {TradeRows.Holding} AND exchange = @Exchange
             """,
            new { Account = accountId, Symbol = symbol, Exchange = Exchanges.Name(exchange) },
            transaction,
            cancellationToken: cancellationToken));
    }

    // The column of a field of ListFields.Trades.
    private static string Column(string field)
    {
        return field switch
        {
            "symbol" => "t.symbol",
            "account" => "t.account_name",
            "strategy" => "t.strategy_name",
            "side" => "t.side",
            "amount" => "(t.amount + t.added_amount)",
            "created" => "t.created_at",
            "entryTime" => "t.opened_at",
            "entry" => "t.entry_price",
            "stop" => "t.stop",
            "target" => "t.target",
            "left" => "t.until",
            "now" => "t.unrealised",
            "state" => "t.state",
            "exitTime" => "t.closed_at",
            "exitReason" => "coalesce(t.close_reason, t.state)",
            "fees" => "t.fees",
            "result" => "t.result",
            "share" => "t.result / (t.amount + t.added_amount)",
            "ideaResult" => "i.result",
            _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Not a field of the list of trades.")
        };
    }
}
