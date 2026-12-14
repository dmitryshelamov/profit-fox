using Dapper;

using FluentMigrator.Runner;

using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using NUnit.Framework.Constraints;

using ProfitFox.Infrastructure.Persistence.Postgres;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Lists;
using ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Trades;
using ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.FluentMigrator;

/// <summary>
///     The migrations of the bench database (design add-bench-service, decision 2; change add-strategy-constructor, task 3.1)
///     and what they make the database refuse: a change of the ledger or of a report, and a second waiting run of one
///     version, period and kind.
/// </summary>
public sealed class MigrationTests
{
    private static readonly string[] BenchTables = ["hypothesis_versions", "ledger", "reports", "runs", "signal_versions", "signals"];

    private static readonly string[] StrategyTables = [.. BenchTables.Concat(["strategies", "strategy_signals", "strategy_versions"]).Order(StringComparer.Ordinal)];

    private static readonly string[] BacktestTables = [.. StrategyTables.Concat(["backtest_set_pairs", "backtest_sets", "backtests"]).Order(StringComparer.Ordinal)];

    private static readonly string[] IdeaTables = ["ideas", "market_pairs", "saved_filters", "scanner_lease", "signal_labels", "strategy_ideas"];

    private static readonly string[] IdeaStageTables = [.. BacktestTables.Concat(IdeaTables).Order(StringComparer.Ordinal)];

    private static readonly string[] ScoreTables = ["label_weights"];

    private static readonly string[] AccountTables = ["exchange_accounts"];

    private static readonly string[] TradeTables = ["trade_carry", "trade_fills", "trade_halt", "trade_orders", "trade_settings", "trader_lease", "trades"];

    private static readonly string[] CandidateTables = ["candidate_attempts", "candidate_days", "candidate_events", "candidate_groups", "candidate_lease", "candidate_profiles"];

    private static readonly string[] PumpTables = ["pump_events", "pump_settings"];

    private static readonly string[] Tables = [.. BacktestTables.Concat(IdeaTables).Concat(ScoreTables).Concat(AccountTables).Concat(TradeTables).Concat(CandidateTables).Concat(PumpTables).Order(StringComparer.Ordinal)];

    [SetUp]
    public async Task Empty()
    {
        await BenchDatabase.Reset();
    }

    [Test]
    public async Task The_migration_runs_on_an_empty_database_and_a_second_time_changes_nothing()
    {
        string connectionString = await BenchDatabase.NewDatabase();

        await using (ServiceProvider services = BenchDatabase.Migrated(connectionString))
        {
            services.MigrateBench();
        }

        Assert.That(await TablesOf(connectionString), Is.EqualTo(Tables));
    }

    [Test]
    public async Task After_the_start_the_strategy_tables_are_there_and_the_database_has_every_migration()
    {
        string connectionString = await BenchDatabase.NewDatabase();

        await BenchDatabase.Migrated(connectionString).DisposeAsync();

        await using var connection = new NpgsqlConnection(connectionString);
        long[] versions = [.. await connection.QueryAsync<long>("SELECT \"Version\" FROM \"VersionInfo\" ORDER BY \"Version\"")];
        Assert.That(versions, Is.EqualTo(new[] { 202611200001L, 202611210001L, 202611220001L, 202611220002L, 202611230001L, 202611230002L, 202611230003L, 202611230004L, 202611250001L, 202611250002L, 202611270001L, 202611280001L, 202611280002L, 202611280003L, 202611280004L, 202611280005L, 202611280006L, 202611280007L, 202611280008L, 202611290001L, 202611290002L, 202611290003L, 202611290004L, 202611290005L, 202611300001L, 202611300002L, 202611300101L, 202611300201L, 202611300202L, 202612010001L, 202612010101L, 202612010102L, 202612010201L, 202612020001L, 202612020002L, 202612020003L, 202612030001L, 202612030101L, 202612040001L, 202612040101L }));
        Assert.That(await TablesOf(connectionString), Is.SupersetOf(new[] { "strategies", "strategy_versions", "strategy_signals" }));
    }

    // Change add-manual-trades, task 3.1: the trades by an idea pass the checks, and without a trade by hand the migration goes
    // back.
    [Test]
    public async Task Down_of_the_manual_trades_migration_gives_the_fields_of_the_idea_back_their_not_null()
    {
        string connectionString = await BenchDatabase.NewDatabase();

        await using (ServiceProvider services = BenchDatabase.Migrated(connectionString))
        {
            using IServiceScope scope = services.CreateScope();
            scope.ServiceProvider.GetRequiredService<IMigrationRunner>().MigrateDown(202612030001);
        }

        await using var connection = new NpgsqlConnection(connectionString);
        string[] nullable = [.. await connection.QueryAsync<string>(
            "SELECT column_name FROM information_schema.columns WHERE table_name = 'trades' AND column_name IN ('idea_id', 'until', 'idea_entry') AND is_nullable = 'YES'")];
        Assert.That(nullable, Is.Empty);
    }

    // Change add-to-trade, task 2.5: a trade before the migration counts its limit from the price of the click and has no adds;
    // down removes only the new columns.
    [Test]
    public async Task The_trades_before_the_adds_get_the_price_of_the_click_as_their_base_and_down_removes_the_columns()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using (ServiceProvider services = BenchDatabase.Migrated(connectionString))
        {
            using IServiceScope scope = services.CreateScope();
            scope.ServiceProvider.GetRequiredService<IMigrationRunner>().MigrateDown(202612040001);
        }

        await using (var before = new NpgsqlConnection(connectionString))
        {
            await before.ExecuteAsync(
                """
                INSERT INTO trades (id, symbol, side, account_name, amount, leverage, click_price, quantity, stop, stop_source, state,
                                    entry_wait_seconds, stop_attempts, created_at)
                VALUES ('5c1e3d2a-0000-0000-0000-000000000001', 'SOLUSDT', 'long', 'Основной', 100, 3, 237.40, 0.4, 231.38, 'limit', 'open',
                        30, 3, now())
                """);
        }

        await BenchDatabase.Migrated(connectionString).DisposeAsync();
        await using var connection = new NpgsqlConnection(connectionString);
        (decimal limitBase, decimal added) = await connection.QuerySingleAsync<(decimal, decimal)>("SELECT limit_base, added_amount FROM trades");
        Assert.That((limitBase, added), Is.EqualTo((237.40m, 0m)));

        await using (ServiceProvider services = BenchDatabase.Migrated(connectionString))
        {
            using IServiceScope scope = services.CreateScope();
            scope.ServiceProvider.GetRequiredService<IMigrationRunner>().MigrateDown(202612040001);
        }

        string[] left = [.. await connection.QueryAsync<string>(
            "SELECT column_name FROM information_schema.columns WHERE column_name IN ('limit_base', 'added_amount', 'click_price', 'add_settled') AND table_name IN ('trades', 'trade_orders') AND NOT (table_name = 'trades' AND column_name = 'click_price')")];
        Assert.That(left, Is.Empty);
    }

    [Test]
    public async Task Down_of_the_strategy_migration_removes_only_its_tables()
    {
        string connectionString = await BenchDatabase.NewDatabase();

        await using (ServiceProvider services = BenchDatabase.Migrated(connectionString))
        {
            using IServiceScope scope = services.CreateScope();
            scope.ServiceProvider.GetRequiredService<IMigrationRunner>().MigrateDown(202611200001);
        }

        Assert.That(await TablesOf(connectionString), Is.EqualTo(BenchTables));
    }

    [Test]
    public async Task The_kind_of_a_strategy_is_a_column_that_may_be_empty_and_down_removes_only_it()
    {
        string connectionString = await BenchDatabase.NewDatabase();

        await using (ServiceProvider services = BenchDatabase.Migrated(connectionString))
        {
            await using var connection = new NpgsqlConnection(connectionString);
            string nullable = await connection.ExecuteScalarAsync<string>(
                "SELECT is_nullable FROM information_schema.columns WHERE table_name = 'strategies' AND column_name = 'kind'") ?? "";
            Assert.That(nullable, Is.EqualTo("YES"), "a strategy saved before kinds keeps an empty kind");

            using IServiceScope scope = services.CreateScope();
            scope.ServiceProvider.GetRequiredService<IMigrationRunner>().MigrateDown(202611210001);
        }

        await using var after = new NpgsqlConnection(connectionString);
        Assert.That(await after.ExecuteScalarAsync<int>("SELECT count(*) FROM information_schema.columns WHERE table_name = 'strategies' AND column_name = 'kind'"), Is.Zero);
        Assert.That(await TablesOf(connectionString), Is.EqualTo(StrategyTables));
    }

    /// <summary>
    ///     Change add-strategy-backtest, task 6.1: the tables of backtests on a database of the version before them, which keeps
    ///     its rows and the columns of its tables, and the schema a Worker waits for is the new one.
    /// </summary>
    [Test]
    public async Task The_backtest_tables_come_on_the_former_database_and_leave_its_tables_as_they_were()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using (ServiceProvider services = BenchDatabase.Migrated(connectionString))
        {
            using IServiceScope scope = services.CreateScope();
            scope.ServiceProvider.GetRequiredService<IMigrationRunner>().MigrateDown(202611220001);
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.ExecuteAsync("INSERT INTO hypothesis_versions (hypothesis_id, version, hash, text) VALUES ('H0001', 1, 'hash', '{}')");
        await connection.ExecuteAsync("INSERT INTO runs (id, hypothesis_id, version, period, kind, status) VALUES ('a', 'H0001', 1, 'exploration', 'verdict', 'finished')");
        string[] before = await ColumnsOf(connection, StrategyTables);
        Assert.That(await TablesOf(connectionString), Is.EqualTo(StrategyTables));

        await BenchDatabase.Migrated(connectionString).DisposeAsync();

        Assert.That(await TablesOf(connectionString), Is.EqualTo(Tables));
        Assert.That(await ColumnsOf(connection, StrategyTables), Is.EqualTo(before), "the former tables keep their columns");
        Assert.That(await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM runs"), Is.EqualTo(1), "and their rows");
        Assert.That(ProfitFox.Infrastructure.Persistence.Postgres.BenchSchema.Expected, Is.GreaterThanOrEqualTo(202611220002L));
    }

    /// <summary>
    ///     Change add-ideas-and-market, task 6.1: the tables of ideas come on the database of the backtests, keep its tables as
    ///     they were, and go back with Down; the schema a Worker waits for is theirs.
    /// </summary>
    [Test]
    public async Task The_idea_tables_come_and_go_back()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using (ServiceProvider services = BenchDatabase.Migrated(connectionString))
        {
            using IServiceScope scope = services.CreateScope();
            scope.ServiceProvider.GetRequiredService<IMigrationRunner>().MigrateDown(202611220002);
        }

        await using var connection = new NpgsqlConnection(connectionString);
        string[] before = await ColumnsOf(connection, BacktestTables);
        Assert.That(await TablesOf(connectionString), Is.EqualTo(BacktestTables));

        await BenchDatabase.Migrated(connectionString).DisposeAsync();

        Assert.That(await TablesOf(connectionString), Is.EqualTo(Tables));
        Assert.That(await ColumnsOf(connection, BacktestTables), Is.EqualTo(before));
        Assert.That(
            await connection.QueryAsync<string>("SELECT indexname FROM pg_indexes WHERE tablename = 'ideas' ORDER BY indexname"),
            Is.EqualTo(new[] { "ideas_birth_ux", "ideas_labels_gin", "ideas_pk", "ideas_state_exit_time_ix", "ideas_state_moment_ix", "ideas_state_score_ix", "ideas_strategy_timeframe_ix", "ideas_symbol_moment_ix" }));
        Assert.That(ProfitFox.Infrastructure.Persistence.Postgres.BenchSchema.Expected, Is.GreaterThanOrEqualTo(202611230001L));
    }

    /// <summary>
    ///     Change add-ideas-and-market, task 18.3: the lease of the scanner gets the failed warm-ups, and Down takes only them
    ///     away.
    /// </summary>
    [Test]
    public async Task The_failures_of_the_scanner_come_on_its_lease_and_go_back()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        const string columns = "SELECT column_name FROM information_schema.columns WHERE table_name = 'scanner_lease' ORDER BY ordinal_position";
        await using (ServiceProvider services = BenchDatabase.Migrated(connectionString))
        {
            Assert.That(
                await connection.QueryAsync<string>(columns),
                Is.EqualTo(new[] { "name", "worker", "until", "live_since", "warmed", "pairs", "failed", "failure", "warmup_left_seconds", "shares" }));
            using IServiceScope scope = services.CreateScope();
            scope.ServiceProvider.GetRequiredService<IMigrationRunner>().MigrateDown(202611230001);
        }

        Assert.That(await connection.QueryAsync<string>(columns), Is.EqualTo(new[] { "name", "worker", "until", "live_since", "warmed", "pairs" }));
        Assert.That(await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM pg_indexes WHERE indexname = 'ideas_state_exit_time_ix'"), Is.Zero, "task 18.16: Down takes the index away");
        Assert.That(await TablesOf(connectionString), Is.EqualTo(IdeaStageTables));
    }

    /// <summary>
    ///     Change add-ideas-and-market, task 19.6: the index of the journal has the missing times of exit last, as the journal
    ///     orders them; Down gives back the index of task 18.16.
    /// </summary>
    [Test]
    public async Task The_index_of_the_journal_puts_the_missing_exit_last_and_goes_back()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        const string index = "SELECT indexdef FROM pg_indexes WHERE indexname = 'ideas_state_exit_time_ix'";
        await using (ServiceProvider services = BenchDatabase.Migrated(connectionString))
        {
            Assert.That(await connection.ExecuteScalarAsync<string>(index), Does.EndWith("(state, exit_time DESC NULLS LAST, moment DESC, id)"));
            using IServiceScope scope = services.CreateScope();
            scope.ServiceProvider.GetRequiredService<IMigrationRunner>().MigrateDown(202611230003);
        }

        Assert.That(await connection.ExecuteScalarAsync<string>(index), Does.EndWith("(state, exit_time DESC)"));
    }

    /// <summary>
    ///     Change add-instrument-kind-filter, task 3.1: the kind of a pair of the snapshot comes on the rows already there as
    ///     crypto, a kind out of the list is refused, and Down takes only the column away.
    /// </summary>
    [Test]
    public async Task The_kind_of_a_pair_comes_on_the_snapshot_as_crypto_refuses_another_value_and_goes_back()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        const string columns = "SELECT column_name FROM information_schema.columns WHERE table_name = 'market_pairs' ORDER BY ordinal_position";
        var registrations = new ServiceCollection();
        PostgresRegistrar.Configure(BenchDatabase.Settings(connectionString), registrations);
        await using ServiceProvider services = registrations.BuildServiceProvider();
        using IServiceScope scope = services.CreateScope();
        IMigrationRunner runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        runner.MigrateUp(202611230004);
        await connection.ExecuteAsync("INSERT INTO market_pairs (symbol, price, updated_at) VALUES ('BTCUSDT', 97000, now()), ('TSLAUSDT', 412.5, now())");

        runner.MigrateUp(202611250001);

        Assert.That(await connection.QueryAsync<(string, string)>("SELECT symbol, kind FROM market_pairs ORDER BY symbol"),
            Is.EqualTo(new[] { ("BTCUSDT", "crypto"), ("TSLAUSDT", "crypto") }));
        await connection.ExecuteAsync("UPDATE market_pairs SET kind = 'stock' WHERE symbol = 'TSLAUSDT'");
        Assert.That(await connection.ExecuteScalarAsync<string>("SELECT kind FROM market_pairs WHERE symbol = 'TSLAUSDT'"), Is.EqualTo("stock"));
        PostgresException? refused = Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("UPDATE market_pairs SET kind = 'spot' WHERE symbol = 'BTCUSDT'"));
        Assert.That(refused!.SqlState, Is.EqualTo(PostgresErrorCodes.CheckViolation));
        Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("INSERT INTO market_pairs (symbol, price, updated_at, kind) VALUES ('ETHUSDT', 3500, now(), NULL)"));

        runner.MigrateDown(202611230004);

        Assert.That(await connection.QueryAsync<string>(columns), Does.Not.Contain("kind"));
        Assert.That(await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM market_pairs"), Is.EqualTo(2));
    }

    /// <summary>
    ///     Change add-idea-score, task 2.1 (design.md, decision 1): the weights of the labels are a table by the text of a label
    ///     with two weights of −3 to +3; a weight of 4 is refused by the database, and Down takes only the table away.
    /// </summary>
    [Test]
    public async Task The_weights_of_the_labels_come_refuse_a_weight_out_of_range_and_go_back()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        var registrations = new ServiceCollection();
        PostgresRegistrar.Configure(BenchDatabase.Settings(connectionString), registrations);
        await using ServiceProvider services = registrations.BuildServiceProvider();
        using IServiceScope scope = services.CreateScope();
        IMigrationRunner runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        runner.MigrateUp(202611270001);

        await connection.ExecuteAsync("INSERT INTO label_weights (text, long_weight, short_weight) VALUES ('↓ BTC 4h', -3, 3)");
        Assert.That(await connection.QuerySingleAsync<(short, short)>("SELECT long_weight, short_weight FROM label_weights WHERE text = '↓ BTC 4h'"), Is.EqualTo(((short)-3, (short)3)));
        PostgresException? tooHigh = Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("INSERT INTO label_weights (text, long_weight, short_weight) VALUES ('фандинг ↑', 4, 0)"));
        Assert.That(tooHigh!.SqlState, Is.EqualTo(PostgresErrorCodes.CheckViolation));
        PostgresException? tooLow = Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("UPDATE label_weights SET short_weight = -4 WHERE text = '↓ BTC 4h'"));
        Assert.That(tooLow!.SqlState, Is.EqualTo(PostgresErrorCodes.CheckViolation));
        PostgresException? twice = Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("INSERT INTO label_weights (text, long_weight, short_weight) VALUES ('↓ BTC 4h', 0, 0)"));
        Assert.That(twice!.SqlState, Is.EqualTo(PostgresErrorCodes.UniqueViolation));

        runner.MigrateDown(202611250002);

        Assert.That(await TablesOf(connectionString), Does.Not.Contain("label_weights"));
        Assert.That(await TablesOf(connectionString), Does.Contain("ideas"));
    }

    /// <summary>
    ///     Change add-idea-score, task 8.1 (design.md, decision 2): the score of an idea comes as a column filled by
    ///     <c>ScoreOf</c> on the ideas and weights already there, with the index of the labels and that of the lists by score;
    ///     Down takes only them away.
    /// </summary>
    [Test]
    public async Task The_score_of_an_idea_comes_filled_from_the_weights_already_there_and_goes_back()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        var registrations = new ServiceCollection();
        PostgresRegistrar.Configure(BenchDatabase.Settings(connectionString), registrations);
        await using ServiceProvider services = registrations.BuildServiceProvider();
        using IServiceScope scope = services.CreateScope();
        IMigrationRunner runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        runner.MigrateUp(202611270001);
        await connection.ExecuteAsync("INSERT INTO label_weights (text, long_weight, short_weight) VALUES ('↓ BTC 4h', -2, 1), ('оборот ↑ 1h', 1, 0), ('⚡ всплеск', 0, -1)");
        await connection.ExecuteAsync(
            """
            INSERT INTO ideas (id, strategy_id, strategy_name, strategy_version, timeframe, symbol, side, moment, size, after_minutes, until, candle_close, labels, state)
            SELECT gen_random_uuid(), gen_random_uuid(), 's', 1, '1h', v.symbol, v.side, now(), 100, 0, now() + interval '1 day', 1, v.labels, v.state
            FROM (VALUES ('AUSDT', 'long', ARRAY['↓ BTC 4h', 'оборот ↑ 1h', '⚡ всплеск'], 'open'),
                         ('BUSDT', 'short', ARRAY['↓ BTC 4h', 'оборот ↑ 1h', '⚡ всплеск'], 'closed'),
                         ('CUSDT', 'long', ARRAY[]::text[], 'open'),
                         ('DUSDT', 'short', ARRAY['без веса', '⚡ всплеск'], 'closed'),
                         ('EUSDT', 'long', ARRAY['↓ BTC 4h'], 'excluded')) AS v(symbol, side, labels, state)
            """);

        runner.MigrateUp(202611280001);

        string scoreOf = ListColumns.ScoreOf("i");
        Assert.That(
            await connection.QueryAsync<(string, int, decimal)>($"SELECT i.symbol, i.score::int, {scoreOf} FROM ideas i ORDER BY i.symbol"),
            Is.EqualTo(new[] { ("AUSDT", -1, -1m), ("BUSDT", 0, 0m), ("CUSDT", 0, 0m), ("DUSDT", -1, -1m), ("EUSDT", -2, -2m) }));
        Assert.That(
            await connection.QueryAsync<string>("SELECT indexdef FROM pg_indexes WHERE tablename = 'ideas' AND indexname IN ('ideas_labels_gin', 'ideas_state_score_ix') ORDER BY indexname"),
            Is.EqualTo(new[]
            {
                "CREATE INDEX ideas_labels_gin ON public.ideas USING gin (labels)",
                "CREATE INDEX ideas_state_score_ix ON public.ideas USING btree (state, score DESC NULLS LAST, moment DESC, id)"
            }));
        Assert.That(await ColumnsOf(connection, ["ideas"]), Does.Contain("ideas.score:smallint:NO"));

        runner.MigrateDown(202611270001);

        Assert.That(await ColumnsOf(connection, ["ideas"]), Has.None.StartsWith("ideas.score:"));
        Assert.That(await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM pg_indexes WHERE tablename = 'ideas' AND indexname IN ('ideas_labels_gin', 'ideas_state_score_ix')"), Is.Zero);
        Assert.That(await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM ideas"), Is.EqualTo(5));
    }

    /// <summary>
    ///     Change decimal-label-weights, task 2.1 (design.md, decision 1, «Migration Plan»): the weights become numbers with
    ///     two digits after the point from −100 to +100 and the score one with two digits; whole weights and scores stay the
    ///     same numbers, the index of the lists by score stays. Down gives back whole weights of −3 to +3 and a whole score
    ///     counted from them.
    /// </summary>
    [Test]
    public async Task The_weights_and_the_score_become_decimal_keep_their_whole_values_and_go_back()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        var registrations = new ServiceCollection();
        PostgresRegistrar.Configure(BenchDatabase.Settings(connectionString), registrations);
        await using ServiceProvider services = registrations.BuildServiceProvider();
        using IServiceScope scope = services.CreateScope();
        IMigrationRunner runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        runner.MigrateUp(202611280001);
        await connection.ExecuteAsync("INSERT INTO label_weights (text, long_weight, short_weight) VALUES ('↓ BTC 4h', -3, 3), ('оборот ↑ 1h', 1, 0), ('⚡ всплеск', 0, -1)");
        await connection.ExecuteAsync(
            """
            INSERT INTO ideas (id, strategy_id, strategy_name, strategy_version, timeframe, symbol, side, moment, size, after_minutes, until, candle_close, labels, state, score)
            SELECT gen_random_uuid(), gen_random_uuid(), 's', 1, '1h', v.symbol, v.side, now(), 100, 0, now() + interval '1 day', 1, v.labels, v.state, v.score
            FROM (VALUES ('AUSDT', 'long', ARRAY['↓ BTC 4h', 'оборот ↑ 1h', '⚡ всплеск'], 'open', -2),
                         ('BUSDT', 'short', ARRAY['↓ BTC 4h', 'оборот ↑ 1h', '⚡ всплеск'], 'closed', 2),
                         ('CUSDT', 'long', ARRAY[]::text[], 'open', 0)) AS v(symbol, side, labels, state, score)
            """);

        runner.MigrateUp(202611280002);

        Assert.That(
            await ColumnsOf(connection, ["label_weights"]),
            Is.EqualTo(new[] { "label_weights.text:text:NO", "label_weights.long_weight:numeric:NO", "label_weights.short_weight:numeric:NO" }));
        Assert.That(await ColumnsOf(connection, ["ideas"]), Does.Contain("ideas.score:numeric:NO"));
        Assert.That(
            await connection.QueryAsync<string>(
                "SELECT column_name || ':' || numeric_precision || ',' || numeric_scale FROM information_schema.columns WHERE table_schema = 'public' AND ((table_name = 'label_weights' AND column_name LIKE '%weight') OR (table_name = 'ideas' AND column_name = 'score')) ORDER BY column_name"),
            Is.EqualTo(new[] { "long_weight:5,2", "score:7,2", "short_weight:5,2" }));
        Assert.That(
            await connection.QueryAsync<(string, decimal, decimal)>("SELECT text, long_weight, short_weight FROM label_weights ORDER BY text COLLATE \"C\""),
            Is.EqualTo(new[] { ("оборот ↑ 1h", 1m, 0m), ("↓ BTC 4h", -3m, 3m), ("⚡ всплеск", 0m, -1m) }));
        Assert.That(
            await connection.QueryAsync<(string, decimal)>("SELECT symbol, score FROM ideas ORDER BY symbol"),
            Is.EqualTo(new[] { ("AUSDT", -2m), ("BUSDT", 2m), ("CUSDT", 0m) }));
        Assert.That(
            await connection.QueryAsync<string>("SELECT indexdef FROM pg_indexes WHERE tablename = 'ideas' AND indexname = 'ideas_state_score_ix'"),
            Is.EqualTo(new[] { "CREATE INDEX ideas_state_score_ix ON public.ideas USING btree (state, score DESC NULLS LAST, moment DESC, id)" }));
        await connection.ExecuteAsync("INSERT INTO label_weights (text, long_weight, short_weight) VALUES ('цена ↓ 15m', 0.25, -100), ('цена ↓ 1d', 100, 2.45)");
        await connection.ExecuteAsync("INSERT INTO ideas (id, strategy_id, strategy_name, strategy_version, timeframe, symbol, side, moment, size, after_minutes, until, candle_close, labels, state) VALUES (gen_random_uuid(), gen_random_uuid(), 's', 1, '1h', 'DUSDT', 'long', now(), 100, 0, now() + interval '1 day', 1, ARRAY['цена ↓ 15m'], 'open')");
        Assert.That(await connection.ExecuteScalarAsync<decimal>("SELECT score FROM ideas WHERE symbol = 'DUSDT'"), Is.Zero, "a new idea still scores 0 by default");
        PostgresException? tooHigh = Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("INSERT INTO label_weights (text, long_weight, short_weight) VALUES ('фандинг ↑', 100.01, 0)"));
        Assert.That(tooHigh!.SqlState, Is.EqualTo(PostgresErrorCodes.CheckViolation));
        PostgresException? tooLow = Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("UPDATE label_weights SET short_weight = -101 WHERE text = '↓ BTC 4h'"));
        Assert.That(tooLow!.SqlState, Is.EqualTo(PostgresErrorCodes.CheckViolation));
        await connection.ExecuteAsync("UPDATE ideas SET score = 1.11 WHERE symbol = 'AUSDT'");

        runner.MigrateDown(202611280001);

        Assert.That(
            await ColumnsOf(connection, ["label_weights"]),
            Is.EqualTo(new[] { "label_weights.text:text:NO", "label_weights.long_weight:smallint:NO", "label_weights.short_weight:smallint:NO" }));
        Assert.That(await ColumnsOf(connection, ["ideas"]), Does.Contain("ideas.score:smallint:NO"));
        Assert.That(
            await connection.QueryAsync<(string, short, short)>("SELECT text, long_weight, short_weight FROM label_weights ORDER BY text COLLATE \"C\""),
            Is.EqualTo(new[] { ("оборот ↑ 1h", (short)1, (short)0), ("цена ↓ 15m", (short)0, (short)-3), ("цена ↓ 1d", (short)3, (short)2), ("↓ BTC 4h", (short)-3, (short)3), ("⚡ всплеск", (short)0, (short)-1) }));
        Assert.That(
            await connection.QueryAsync<(string, short)>("SELECT symbol, score FROM ideas ORDER BY symbol"),
            Is.EqualTo(new[] { ("AUSDT", (short)-2), ("BUSDT", (short)2), ("CUSDT", (short)0), ("DUSDT", (short)0) }),
            "the score is counted again from the whole weights");
        PostgresException? oldRange = Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("UPDATE label_weights SET long_weight = 4 WHERE text = '↓ BTC 4h'"));
        Assert.That(oldRange!.SqlState, Is.EqualTo(PostgresErrorCodes.CheckViolation));
        Assert.That(await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM pg_indexes WHERE tablename = 'ideas' AND indexname = 'ideas_state_score_ix'"), Is.EqualTo(1));
    }

    /// <summary>
    ///     Change add-exchange-accounts, task 3.2 (design.md, decision 3, «Migration Plan»): the table of the accounts with the
    ///     secret only in its encrypted parts and one name without regard to case and one UID; Down removes the table with the
    ///     secrets and nothing else.
    /// </summary>
    [Test]
    public async Task The_accounts_table_keeps_the_secret_encrypted_and_down_removes_it()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        await using ServiceProvider services = BenchDatabase.Migrated(connectionString);
        using IServiceScope scope = services.CreateScope();
        IMigrationRunner runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();

        Assert.That(
            await ColumnsOf(connection, ["exchange_accounts"]),
            Is.EqualTo(new[]
            {
                "exchange_accounts.id:uuid:NO", "exchange_accounts.name:text:NO", "exchange_accounts.api_key:text:YES",
                "exchange_accounts.secret_nonce:bytea:NO", "exchange_accounts.secret_ciphertext:bytea:NO", "exchange_accounts.secret_tag:bytea:NO",
                "exchange_accounts.uid:bigint:YES", "exchange_accounts.created_at:timestamp with time zone:NO",
                "exchange_accounts.margin_mode:text:YES", "exchange_accounts.fills_cursor_at:timestamp with time zone:YES",
                "exchange_accounts.feed:text:YES", "exchange_accounts.feed_changed_at:timestamp with time zone:YES",
                "exchange_accounts.exchange:text:NO", "exchange_accounts.broker_account:text:YES",
                "exchange_accounts.broker_account_name:text:YES", "exchange_accounts.tariff:text:YES"
            }));
        Assert.That(
            await connection.QueryAsync<string>("SELECT indexdef FROM pg_indexes WHERE tablename = 'exchange_accounts' AND indexname LIKE '%_ux' ORDER BY indexname"),
            Is.EqualTo(new[]
            {
                "CREATE UNIQUE INDEX exchange_accounts_broker_account_ux ON public.exchange_accounts USING btree (broker_account) WHERE (broker_account IS NOT NULL)",
                "CREATE UNIQUE INDEX exchange_accounts_name_ux ON public.exchange_accounts USING btree (lower(name))",
                "CREATE UNIQUE INDEX exchange_accounts_uid_ux ON public.exchange_accounts USING btree (uid)"
            }));

        runner.MigrateDown(202611280002);

        Assert.That(await TablesOf(connectionString), Is.EqualTo(Tables.Except(AccountTables).Except(TradeTables).Except(CandidateTables).Except(PumpTables).ToArray()));
    }

    /// <summary>
    ///     Change add-exchange-accounts, task 3.3 (design.md, decision 11): the margin mode of an account is a column that may be
    ///     empty, an account of before keeps none; Down removes only the column and keeps the accounts.
    /// </summary>
    [Test]
    public async Task The_margin_mode_is_a_column_that_may_be_empty_and_down_removes_only_it()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        var registrations = new ServiceCollection();
        PostgresRegistrar.Configure(BenchDatabase.Settings(connectionString), registrations);
        await using ServiceProvider services = registrations.BuildServiceProvider();
        using IServiceScope scope = services.CreateScope();
        IMigrationRunner runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        runner.MigrateUp(202611280003);
        await connection.ExecuteAsync("INSERT INTO exchange_accounts VALUES (gen_random_uuid(), 'Основной', 'key', '\\x00', '\\x00', '\\x00', 104857321, now())");

        runner.MigrateUp(202611280004);

        Assert.That(await ColumnsOf(connection, ["exchange_accounts"]), Does.Contain("exchange_accounts.margin_mode:text:YES"));
        Assert.That(await connection.ExecuteScalarAsync<string?>("SELECT margin_mode FROM exchange_accounts"), Is.Null);

        runner.MigrateDown(202611280003);

        Assert.That(await ColumnsOf(connection, ["exchange_accounts"]), Has.None.StartsWith("exchange_accounts.margin_mode:"));
        Assert.That(await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM exchange_accounts"), Is.EqualTo(1));
    }

    /// <summary>
    ///     Change add-tinvest-accounts, task 2.3 (design.md, decision 1, «Migration Plan»): an account of before is read as one
    ///     of bybit with its UID and key; the database refuses another exchange, an account of tinvest without its account at
    ///     the broker, one of bybit without its UID or key, and a second account of one account at the broker; Down gives the
    ///     columns of before back and keeps the accounts of Bybit.
    /// </summary>
    [Test]
    public async Task The_exchange_of_an_account_comes_as_bybit_checks_the_row_by_it_and_goes_back()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        var registrations = new ServiceCollection();
        PostgresRegistrar.Configure(BenchDatabase.Settings(connectionString), registrations);
        await using ServiceProvider services = registrations.BuildServiceProvider();
        using IServiceScope scope = services.CreateScope();
        IMigrationRunner runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        runner.MigrateUp(202611290002);
        string[] before = await ColumnsOf(connection, ["exchange_accounts"]);
        await connection.ExecuteAsync("INSERT INTO exchange_accounts (id, name, api_key, secret_nonce, secret_ciphertext, secret_tag, uid, created_at, margin_mode) VALUES (gen_random_uuid(), 'Основной', 'key', '\\x00', '\\x00', '\\x00', 104857321, now(), 'REGULAR_MARGIN')");

        runner.MigrateUp(202611300101);

        Assert.That(
            await connection.QuerySingleAsync<(string, long?, string?, string?)>("SELECT exchange, uid, api_key, margin_mode FROM exchange_accounts"),
            Is.EqualTo(("bybit", (long?)104857321, (string?)"key", (string?)"REGULAR_MARGIN")),
            "spec «Прежние аккаунты»");
        await connection.ExecuteAsync(Insert("Акции", "tinvest", "NULL", "NULL", "'2000123456'"));
        await connection.ExecuteAsync(Insert("Акции 2", "tinvest", "NULL", "NULL", "'2000777777'"));
        Assert.That(await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM exchange_accounts WHERE exchange = 'tinvest'"), Is.EqualTo(2));

        Assert.That(() => connection.ExecuteAsync(Insert("Без счёта", "tinvest", "NULL", "NULL", "NULL")), Refused("23514"), "tinvest without its account at the broker");
        Assert.That(() => connection.ExecuteAsync(Insert("Без UID", "bybit", "NULL", "'key-2'", "NULL")), Refused("23514"), "bybit without its UID");
        Assert.That(() => connection.ExecuteAsync(Insert("Без ключа", "bybit", "104850011", "NULL", "NULL")), Refused("23514"), "bybit without its key");
        Assert.That(() => connection.ExecuteAsync(Insert("Биржа", "binance", "104850011", "'key-3'", "NULL")), Refused("23514"), "another exchange");
        Assert.That(() => connection.ExecuteAsync(Insert("Тот же счёт", "tinvest", "NULL", "NULL", "'2000123456'")), Refused("23505"), "a second account of one account at the broker");

        Assert.That(() => runner.MigrateDown(202611290002), Throws.Exception, "Down stops on an account of tinvest");
        await connection.ExecuteAsync("DELETE FROM exchange_accounts WHERE exchange = 'tinvest'");
        runner.MigrateDown(202611290002);

        Assert.That(await ColumnsOf(connection, ["exchange_accounts"]), Is.EqualTo(before));
        Assert.That(await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM exchange_accounts"), Is.EqualTo(1));
    }

    private static string Insert(string name, string exchange, string uid, string apiKey, string brokerAccount)
    {
        return $"INSERT INTO exchange_accounts (id, name, api_key, secret_nonce, secret_ciphertext, secret_tag, uid, created_at, exchange, broker_account) VALUES (gen_random_uuid(), '{name}', {apiKey}, '\\x00', '\\x00', '\\x00', {uid}, now(), '{exchange}', {brokerAccount})";
    }

    private static IResolveConstraint Refused(string state)
    {
        return Throws.InstanceOf<PostgresException>().With.Property(nameof(PostgresException.SqlState)).EqualTo(state);
    }

    /// <summary>
    ///     Change take-idea-trades, task 4.1 (design.md, decisions 1, 3 and 12): the tables of the trades come, the database
    ///     refuses a second trade that holds the same pair on the same account — another account, another pair or a closed
    ///     trade does not stop it —, and Down of each migration gives back the schema before it.
    /// </summary>
    [Test]
    public async Task The_trade_tables_refuse_a_second_holding_trade_of_a_pair_and_each_down_gives_the_schema_back()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        var registrations = new ServiceCollection();
        PostgresRegistrar.Configure(BenchDatabase.Settings(connectionString), registrations);
        await using ServiceProvider services = registrations.BuildServiceProvider();
        using IServiceScope scope = services.CreateScope();
        IMigrationRunner runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        runner.MigrateUp(202611280004);
        string[] tables = await TablesOf(connectionString);
        string[] accounts = await ColumnsOf(connection, ["exchange_accounts"]);
        runner.MigrateUp(202611280008);
        string[] all = await TablesOf(connectionString);
        // The charges for the carry come later (change take-moex-idea-trades), the tables of the candidates too.
        Assert.That(all, Is.EqualTo(Tables.Except(["trade_carry"]).Except(CandidateTables).Except(PumpTables).ToArray()));

        await connection.ExecuteAsync("INSERT INTO exchange_accounts (id, name, api_key, secret_nonce, secret_ciphertext, secret_tag, uid, created_at) VALUES ('00000000-0000-0000-0000-00000000000a', 'Основной', 'k1', '\\x00', '\\x00', '\\x00', 1, now()), ('00000000-0000-0000-0000-00000000000b', 'Суб', 'k2', '\\x00', '\\x00', '\\x00', 2, now())");
        await AddTrade(connection, "00000000-0000-0000-0000-00000000000a", "BTCUSDT", "open");
        await AddTrade(connection, "00000000-0000-0000-0000-00000000000b", "BTCUSDT", "pending");
        await AddTrade(connection, "00000000-0000-0000-0000-00000000000a", "ETHUSDT", "error");
        await AddTrade(connection, "00000000-0000-0000-0000-00000000000a", "ETHUSDT", "closed");
        foreach (string state in new[] { "pending", "open", "closing", "error" })
        {
            Assert.That(
                () => AddTrade(connection, "00000000-0000-0000-0000-00000000000a", "BTCUSDT", state),
                Throws.InstanceOf<PostgresException>().With.Property(nameof(PostgresException.SqlState)).EqualTo("23505"),
                state);
        }

        await connection.ExecuteAsync("DELETE FROM trades");

        runner.MigrateDown(202611280007);
        Assert.That(await ColumnsOf(connection, ["exchange_accounts"]), Is.EqualTo(accounts));
        runner.MigrateDown(202611280006);
        Assert.That(await TablesOf(connectionString), Is.EqualTo(all.Except(["trade_halt", "trader_lease"]).ToArray()));
        runner.MigrateDown(202611280005);
        Assert.That(await TablesOf(connectionString), Is.EqualTo(all.Except(["trade_halt", "trader_lease", "trades", "trade_orders", "trade_fills"]).ToArray()));
        runner.MigrateDown(202611280004);
        Assert.That(await TablesOf(connectionString), Is.EqualTo(tables));
    }

    /// <summary>
    ///     Change add-trade-window, task 2.2 (design.md, decision 2): the end of the idea of a trade written before comes as its
    ///     end and may not be empty; Down removes only the column and keeps the trades.
    /// </summary>
    [Test]
    public async Task The_end_of_the_idea_of_a_trade_comes_from_its_end_and_down_removes_only_it()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        var registrations = new ServiceCollection();
        PostgresRegistrar.Configure(BenchDatabase.Settings(connectionString), registrations);
        await using ServiceProvider services = registrations.BuildServiceProvider();
        using IServiceScope scope = services.CreateScope();
        IMigrationRunner runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        runner.MigrateUp(202611290002);
        await connection.ExecuteAsync("INSERT INTO exchange_accounts (id, name, api_key, secret_nonce, secret_ciphertext, secret_tag, uid, created_at) VALUES ('00000000-0000-0000-0000-00000000000a', 'Основной', 'k1', '\\x00', '\\x00', '\\x00', 1, now())");
        await AddTrade(connection, "00000000-0000-0000-0000-00000000000a", "BTCUSDT", "open");

        runner.MigrateUp(202611290003);

        Assert.That(await ColumnsOf(connection, ["trades"]), Does.Contain("trades.idea_until:timestamp with time zone:NO"));
        Assert.That(await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM trades WHERE idea_until = until"), Is.EqualTo(1));
        // The repository reads the columns of the later migrations too.
        runner.MigrateUp();
        await using (var source = NpgsqlDataSource.Create(connectionString))
        {
            Trade read = (await new TradeRepository(source).HoldingAsync(CancellationToken.None)).Single().Trade;
            Assert.That(read.IdeaUntil, Is.EqualTo(read.Until));
        }

        runner.MigrateDown(202611290002);

        Assert.That(await ColumnsOf(connection, ["trades"]), Has.None.StartsWith("trades.idea_until:"));
        Assert.That(await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM trades"), Is.EqualTo(1));
    }

    /// <summary>
    ///     Change apply-loss-limit-to-open-trades, task 3.1 (design.md, decision 8): a trade waiting for its entry or open gets
    ///     the stop of its idea — its own stop when it is the stop of the idea, the stop of its idea counted from the entry of
    ///     the click when the idea is still there, none otherwise —; no trade knows the limit its stop was counted by, so the
    ///     Worker counts every one anew; no stop waits to be sent. Down removes only the columns and keeps the trades.
    /// </summary>
    [Test]
    public async Task The_stop_of_the_idea_of_an_open_trade_comes_from_its_stop_or_its_idea_and_down_removes_only_it()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        var registrations = new ServiceCollection();
        PostgresRegistrar.Configure(BenchDatabase.Settings(connectionString), registrations);
        await using ServiceProvider services = registrations.BuildServiceProvider();
        using IServiceScope scope = services.CreateScope();
        IMigrationRunner runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        runner.MigrateUp(202611290003);
        await connection.ExecuteAsync("INSERT INTO exchange_accounts (id, name, api_key, secret_nonce, secret_ciphertext, secret_tag, uid, created_at) VALUES ('00000000-0000-0000-0000-00000000000a', 'Основной', 'k1', '\\x00', '\\x00', '\\x00', 1, now())");
        const string longIdea = "00000000-0000-0000-0000-0000000000b1";
        const string shortIdea = "00000000-0000-0000-0000-0000000000b2";
        await AddIdea(connection, longIdea, "long", 0.15, entry: 99.5);
        await AddIdea(connection, shortIdea, "short", 0.08, entry: null);
        Guid byIdea = await AddTrade(connection, "BTCUSDT", "open", "idea", 0.9m, Guid.NewGuid(), "long", 1m);
        Guid byLimit = await AddTrade(connection, "ETHUSDT", "open", "limit", 97m, Guid.Parse(longIdea), "long", 100m);
        Guid shortByLimit = await AddTrade(connection, "LABUSDT", "pending", "limit", 103m, Guid.Parse(shortIdea), "short", 100m);
        Guid ideaGone = await AddTrade(connection, "XPINUSDT", "open", "limit", 97m, Guid.NewGuid(), "long", 100m);
        Guid closed = await AddTrade(connection, "LRCUSDT", "closed", "idea", 0.9m, Guid.NewGuid(), "long", 1m);

        runner.MigrateUp(202611290004);

        Assert.That(await ColumnsOf(connection, ["trades"]), Is.SupersetOf(new[] { "trades.idea_stop:numeric:YES", "trades.loss_limit:numeric:YES", "trades.stop_moved:boolean:NO" }));
        var rows = (await connection.QueryAsync<(Guid Id, decimal? IdeaStop, decimal? LossLimit, bool StopMoved)>("SELECT id, idea_stop, loss_limit, stop_moved FROM trades"))
            .ToDictionary(row => row.Id, row => (row.IdeaStop, row.LossLimit, row.StopMoved));
        Assert.Multiple(() =>
        {
            Assert.That(rows[byIdea], Is.EqualTo(((decimal?)0.9m, (decimal?)null, false)));
            Assert.That(rows[byLimit].IdeaStop, Is.EqualTo(85m), "the entry of the click 100 and the stop of the idea 15 %");
            Assert.That(rows[shortByLimit].IdeaStop, Is.EqualTo(108m), "a short: 8 % above the entry of the click");
            Assert.That(rows[ideaGone], Is.EqualTo(((decimal?)null, (decimal?)null, false)));
            Assert.That(rows[closed].IdeaStop, Is.Null, "a closed trade is not counted anew");
        });
        // The repository reads the columns of the latest migration (change edit-trade-stop-and-plan added one).
        runner.MigrateUp();
        await using (var source = NpgsqlDataSource.Create(connectionString))
        {
            Trade read = (await new TradeRepository(source).HoldingAsync(CancellationToken.None)).Single(book => book.Trade.Id == byLimit).Trade;
            Assert.That((read.IdeaStop, read.LossLimit, read.StopMoved), Is.EqualTo(((decimal?)85m, (decimal?)null, false)));
        }

        runner.MigrateDown(202611290003);

        Assert.That(await ColumnsOf(connection, ["trades"]), Has.None.Matches<string>(column => column.StartsWith("trades.idea_stop:") || column.StartsWith("trades.loss_limit:") || column.StartsWith("trades.stop_moved:")));
        Assert.That(await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM trades"), Is.EqualTo(5));
    }

    /// <summary>
    ///     Change hand-stop-over-loss-limit, task 2.5 (design.md, decision 8): the source of a stop may be <c>hand</c>, a word
    ///     that is no source is refused, and down reads a stop set by hand as the stop of the idea.
    /// </summary>
    [Test]
    public async Task A_stop_set_by_hand_comes_as_a_source_of_the_stop_and_down_reads_it_as_the_stop_of_the_idea()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        var registrations = new ServiceCollection();
        PostgresRegistrar.Configure(BenchDatabase.Settings(connectionString), registrations);
        await using ServiceProvider services = registrations.BuildServiceProvider();
        using IServiceScope scope = services.CreateScope();
        IMigrationRunner runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        runner.MigrateUp(202611290005);
        await connection.ExecuteAsync("INSERT INTO exchange_accounts (id, name, api_key, secret_nonce, secret_ciphertext, secret_tag, uid, created_at) VALUES ('00000000-0000-0000-0000-00000000000a', 'Основной', 'k1', '\\x00', '\\x00', '\\x00', 1, now())");
        Guid byLimit = await AddTrade(connection, "ETHUSDT", "open", "limit", 97m, Guid.NewGuid(), "long", 100m);
        Assert.That(() => AddTrade(connection, "BTCUSDT", "open", "hand", 95m, Guid.NewGuid(), "long", 100m),
            Throws.InstanceOf<PostgresException>().With.Property(nameof(PostgresException.SqlState)).EqualTo("23514"), "no stop by hand before the migration");

        runner.MigrateUp(202611300002);

        Guid byHand = await AddTrade(connection, "BTCUSDT", "open", "hand", 95m, Guid.NewGuid(), "long", 100m);
        Assert.That(() => AddTrade(connection, "LABUSDT", "open", "foo", 95m, Guid.NewGuid(), "long", 100m),
            Throws.InstanceOf<PostgresException>().With.Property(nameof(PostgresException.SqlState)).EqualTo("23514"));
        Assert.That(await connection.ExecuteScalarAsync<string>("SELECT stop_source FROM trades WHERE id = @Id", new { Id = byHand }), Is.EqualTo("hand"));

        runner.MigrateDown(202611290005);

        var sources = (await connection.QueryAsync<(Guid Id, string Source, decimal Stop)>("SELECT id, stop_source, stop FROM trades")).ToDictionary(row => row.Id, row => (row.Source, row.Stop));
        Assert.Multiple(() =>
        {
            Assert.That(sources[byHand], Is.EqualTo(("idea", 95m)));
            Assert.That(sources[byLimit], Is.EqualTo(("limit", 97m)));
        });
        Assert.That(() => AddTrade(connection, "LABUSDT", "open", "hand", 95m, Guid.NewGuid(), "long", 100m),
            Throws.InstanceOf<PostgresException>().With.Property(nameof(PostgresException.SqlState)).EqualTo("23514"), "down gives the former check back");
    }

    /// <summary>
    ///     Change add-trade-events, task 2.1 (design.md, decision 1): an order keeps when the exchange took it and when it
    ///     ended; the orders written before the change have neither, and down removes both columns and keeps the orders.
    /// </summary>
    [Test]
    public async Task The_moments_of_an_order_are_empty_columns_for_the_orders_before_and_down_removes_them()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        var registrations = new ServiceCollection();
        PostgresRegistrar.Configure(BenchDatabase.Settings(connectionString), registrations);
        await using ServiceProvider services = registrations.BuildServiceProvider();
        using IServiceScope scope = services.CreateScope();
        IMigrationRunner runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        runner.MigrateUp(202611300202);
        await connection.ExecuteAsync("INSERT INTO exchange_accounts (id, name, api_key, secret_nonce, secret_ciphertext, secret_tag, uid, created_at) VALUES ('00000000-0000-0000-0000-00000000000a', 'Основной', 'k1', '\\x00', '\\x00', '\\x00', 1, now())");
        Guid trade = await AddTrade(connection, "SOLUSDT", "closed", "idea", 95m, Guid.NewGuid(), "long", 100m);
        await connection.ExecuteAsync(
            "INSERT INTO trade_orders (trade_id, number, purpose, quantity, status, attempts, next_attempt_at, created_at) VALUES (@Trade, 1, 'entry', 0.4, 'filled', 1, now(), now())",
            new { Trade = trade });

        runner.MigrateUp(202612010001);

        Assert.That(await ColumnsOf(connection, ["trade_orders"]), Is.SupersetOf(new[] { "trade_orders.sent_at:timestamp with time zone:YES", "trade_orders.ended_at:timestamp with time zone:YES" }));
        (DateTimeOffset? sent, DateTimeOffset? ended) = await connection.QuerySingleAsync<(DateTimeOffset?, DateTimeOffset?)>("SELECT sent_at, ended_at FROM trade_orders WHERE trade_id = @Trade", new { Trade = trade });
        Assert.That((sent, ended), Is.EqualTo(((DateTimeOffset?)null, (DateTimeOffset?)null)), "an order written before the change has no moments");

        runner.MigrateDown(202611300202);

        Assert.That(await ColumnsOf(connection, ["trade_orders"]), Has.None.Matches<string>(column => column.StartsWith("trade_orders.sent_at:") || column.StartsWith("trade_orders.ended_at:")));
        Assert.That(await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM trade_orders"), Is.EqualTo(1));
    }

    private static Task<int> AddIdea(NpgsqlConnection connection, string id, string side, double stop, double? entry)
    {
        return connection.ExecuteAsync(
            """
            INSERT INTO ideas (id, strategy_id, strategy_name, strategy_version, timeframe, symbol, side, moment, size, after_minutes, until, stop, candle_close, state, entry_price)
            VALUES (@Id::uuid, gen_random_uuid(), 's', 1, '1h', 'ETHUSDT', @Side, now(), 1, 60, now(), @Stop, 101, 'open', @Entry)
            """,
            new { Id = id, Side = side, Stop = stop, Entry = entry });
    }

    // A trade of the account a: the entry of the idea at the click is 100 unless the test gives it.
    private static async Task<Guid> AddTrade(NpgsqlConnection connection, string symbol, string state, string source, decimal stop, Guid idea, string side, decimal ideaEntry)
    {
        var id = Guid.NewGuid();
        await connection.ExecuteAsync(
            """
            INSERT INTO trades (id, idea_id, symbol, side, strategy_id, strategy_name, strategy_version, timeframe, idea_moment, idea_until, until, idea_entry,
                                account_id, account_name, amount, leverage, click_price, quantity, stop, stop_source, state, entry_wait_seconds, stop_attempts, created_at)
            VALUES (@Id, @Idea, @Symbol, @Side, gen_random_uuid(), 's', 1, '1h', now(), now(), now(), @IdeaEntry,
                    '00000000-0000-0000-0000-00000000000a', 'a', 100, 3, 100, 1, @Stop, @Source, @State, 30, 3, now())
            """,
            new { Id = id, Idea = idea, Symbol = symbol, Side = side, IdeaEntry = ideaEntry, Stop = stop, Source = source, State = state });
        return id;
    }

    private static Task<int> AddTrade(NpgsqlConnection connection, string account, string symbol, string state)
    {
        return connection.ExecuteAsync(
            """
            INSERT INTO trades (id, idea_id, symbol, side, strategy_id, strategy_name, strategy_version, timeframe, idea_moment, until, idea_entry,
                                account_id, account_name, amount, leverage, click_price, quantity, stop, stop_source, state, entry_wait_seconds, stop_attempts, created_at)
            VALUES (gen_random_uuid(), gen_random_uuid(), @Symbol, 'long', gen_random_uuid(), 's', 1, '1h', now(), now(), 1,
                    @Account::uuid, 'a', 100, 1, 1, 1, 0.9, 'limit', @State, 30, 3, now())
            """,
            new { Account = account, Symbol = symbol, State = state });
    }

    private static async Task<string[]> ColumnsOf(NpgsqlConnection connection, string[] tables)
    {
        return [.. await connection.QueryAsync<string>(
            "SELECT table_name || '.' || column_name || ':' || data_type || ':' || is_nullable FROM information_schema.columns WHERE table_schema = 'public' AND table_name = ANY(@Tables) ORDER BY table_name, ordinal_position",
            new { Tables = tables })];
    }

    [Test]
    public async Task A_version_of_a_strategy_keeps_the_version_of_the_signal_it_points_at()
    {
        await Execute("INSERT INTO signals (id, name, layout, version) VALUES ('00000000-0000-0000-0000-000000000001', 'funding-high', '{}', 1)");
        await Execute("INSERT INTO signal_versions (signal_id, version, graph) VALUES ('00000000-0000-0000-0000-000000000001', 1, '{}')");
        await Execute("INSERT INTO strategies (id, name, layout, version) VALUES ('00000000-0000-0000-0000-000000000002', 'funding-short', '{}', 1)");
        await Execute("INSERT INTO strategy_versions (strategy_id, version, graph) VALUES ('00000000-0000-0000-0000-000000000002', 1, '{}')");
        await Execute("INSERT INTO strategy_signals (strategy_id, version, node, signal_id, signal_version) VALUES ('00000000-0000-0000-0000-000000000002', 1, 's', '00000000-0000-0000-0000-000000000001', 1)");

        Assert.That(() => Execute("DELETE FROM signals"), Throws.InstanceOf<PostgresException>().With.Property(nameof(PostgresException.SqlState)).EqualTo("23503"));
        Assert.That(
            () => Execute("INSERT INTO strategy_signals (strategy_id, version, node, signal_id, signal_version) VALUES ('00000000-0000-0000-0000-000000000002', 1, 't', '00000000-0000-0000-0000-000000000001', 2)"),
            Throws.InstanceOf<PostgresException>().With.Property(nameof(PostgresException.SqlState)).EqualTo("23503"), "no such version");

        await Execute("DELETE FROM strategies");
        await Execute("DELETE FROM signals");
        Assert.That(await Scalar<int>("SELECT count(*) FROM signal_versions"), Is.Zero, "deleting the strategy lifts the refusal");
    }

    [Test]
    public async Task A_line_of_the_ledger_is_never_changed_or_deleted()
    {
        await AddLine("run-1");

        Assert.That(() => Execute("UPDATE ledger SET status = 'passed' WHERE run_id = 'run-1'"), Throws.InstanceOf<PostgresException>().With.Property(nameof(PostgresException.SqlState)).EqualTo("23001"));
        Assert.That(() => Execute("DELETE FROM ledger WHERE run_id = 'run-1'"), Throws.InstanceOf<PostgresException>().With.Property(nameof(PostgresException.SqlState)).EqualTo("23001"));
        Assert.That(await Scalar<string>("SELECT status FROM ledger WHERE run_id = 'run-1'"), Is.EqualTo("rejected"));
    }

    [Test]
    public async Task A_report_is_never_changed_or_deleted()
    {
        await AddLine("run-1");
        await Execute("INSERT INTO reports (run_id, text) VALUES ('run-1', 'report')");

        Assert.That(() => Execute("UPDATE reports SET text = 'other' WHERE run_id = 'run-1'"), Throws.InstanceOf<PostgresException>().With.Property(nameof(PostgresException.SqlState)).EqualTo("23001"));
        Assert.That(() => Execute("DELETE FROM reports WHERE run_id = 'run-1'"), Throws.InstanceOf<PostgresException>().With.Property(nameof(PostgresException.SqlState)).EqualTo("23001"));
        Assert.That(await Scalar<string>("SELECT text FROM reports WHERE run_id = 'run-1'"), Is.EqualTo("report"));
    }

    [Test]
    public async Task A_second_waiting_run_of_the_same_version_period_and_kind_is_refused_by_the_index()
    {
        await AddHypothesis();
        await Execute("INSERT INTO runs (id, hypothesis_id, version, period, kind, status) VALUES ('a', 'H0001', 1, 'exploration', 'verdict', 'queued')");

        Assert.That(
            () => Execute("INSERT INTO runs (id, hypothesis_id, version, period, kind, status) VALUES ('b', 'H0001', 1, 'exploration', 'verdict', 'queued')"),
            Throws.InstanceOf<PostgresException>().With.Property(nameof(PostgresException.SqlState)).EqualTo("23505"));
        Assert.That(
            () => Execute("INSERT INTO runs (id, hypothesis_id, version, period, kind, status) VALUES ('c', 'H0001', 1, 'exploration', 'verdict', 'running')"),
            Throws.InstanceOf<PostgresException>().With.Property(nameof(PostgresException.SqlState)).EqualTo("23505"), "a running run counts too");
    }

    [Test]
    public async Task Another_kind_period_or_a_finished_run_does_not_stop_a_new_one()
    {
        await AddHypothesis();
        await Execute("INSERT INTO runs (id, hypothesis_id, version, period, kind, status) VALUES ('a', 'H0001', 1, 'exploration', 'verdict', 'queued')");

        await Execute("INSERT INTO runs (id, hypothesis_id, version, period, kind, status) VALUES ('b', 'H0001', 1, 'exploration', 'parity', 'queued')");
        await Execute("INSERT INTO runs (id, hypothesis_id, version, period, kind, status) VALUES ('c', 'H0001', 1, 'holdout', 'verdict', 'queued')");
        await Execute("UPDATE runs SET status = 'finished' WHERE id = 'a'");
        await Execute("INSERT INTO runs (id, hypothesis_id, version, period, kind, status) VALUES ('d', 'H0001', 1, 'exploration', 'verdict', 'queued')");

        Assert.That(await Scalar<int>("SELECT count(*) FROM runs"), Is.EqualTo(4));
    }

    /// <summary>
    ///     Change edit-trade-stop-and-plan, task 2.4 (design.md, Migration Plan): the refusal of a stop, the mark of an order to
    ///     cancel and a trailing to clear come in; a stop of the idea beyond the click on the side of the profit of a trade still
    ///     led is cleared, and Down takes the columns away.
    /// </summary>
    [Test]
    public async Task The_stop_refusal_migration_clears_a_stop_of_the_idea_beyond_the_click_and_goes_back()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        var registrations = new ServiceCollection();
        PostgresRegistrar.Configure(BenchDatabase.Settings(connectionString), registrations);
        await using ServiceProvider services = registrations.BuildServiceProvider();
        using IServiceScope scope = services.CreateScope();
        IMigrationRunner runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        runner.MigrateUp(202611290004);
        Trade beyond = TradeGenerator.Long(ideaStop: 240m, lossLimit: 3m);
        Trade below = TradeGenerator.Long(ideaStop: 231.38m, lossLimit: 3m);
        Trade closed = TradeGenerator.Long(ideaStop: 240m, lossLimit: 3m);
        // The accounts of the generator are not in the table: the check of the reference is off for these rows only.
        await connection.OpenAsync();
        await connection.ExecuteAsync("SET session_replication_role = replica");
        // The insert of the schema of then: the columns of the exchange of a trade come later (change take-moex-idea-trades),
        // and the own duration of a trade on a share later still (change edit-share-trade-stop-and-end), and the base of the
        // limit and the sum of the adds last (change add-to-trade).
        string insert = TradeRows.InsertTrade
            .Replace(", exchange, instrument_uid, lot, currency, fee_rate, idea_after_seconds, trading_after, limit_base, added_amount", "", StringComparison.Ordinal)
            .Replace(", @Exchange, @InstrumentUid, @Lot, @Currency, @FeeRate, @IdeaAfterSeconds, @TradingAfter, @LimitBase, @AddedAmount", "", StringComparison.Ordinal);
        foreach (Trade trade in new[] { beyond, below, closed })
        {
            await connection.ExecuteAsync(insert, TradeRows.Insert(trade));
        }

        await connection.ExecuteAsync("SET session_replication_role = DEFAULT");

        await connection.ExecuteAsync("UPDATE trades SET state = 'open' WHERE id = ANY(@Ids)", new { Ids = new[] { beyond.Id, below.Id } });
        await connection.ExecuteAsync("UPDATE trades SET state = 'closed' WHERE id = @Id", new { closed.Id });

        runner.MigrateUp(202611290005);

        Assert.That(
            await connection.QueryAsync<(Guid, decimal?)>("SELECT id, idea_stop FROM trades"),
            Is.EquivalentTo(new[] { (beyond.Id, (decimal?)null), (below.Id, (decimal?)231.38m), (closed.Id, (decimal?)240m) }));
        await connection.ExecuteAsync("UPDATE trades SET trailing_state = 'clearing', stop_refusal = 'Bybit: нет' WHERE id = @Id", new { beyond.Id });
        Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("UPDATE trades SET trailing_state = 'gone' WHERE id = @Id", new { beyond.Id }));

        runner.MigrateDown(202611290004);

        const string columns = "SELECT column_name FROM information_schema.columns WHERE table_name IN ('trades', 'trade_orders')";
        Assert.That(await connection.QueryAsync<string>(columns), Does.Not.Contain("stop_refusal").And.Not.Contain("cancel_requested"));
        Assert.That(await connection.ExecuteScalarAsync<string?>("SELECT trailing_state FROM trades WHERE id = @Id", new { beyond.Id }), Is.Null);
    }

    private static async Task<string[]> TablesOf(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        return [.. await connection.QueryAsync<string>("SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_name <> 'VersionInfo' ORDER BY table_name")];
    }

    private static Task AddHypothesis()
    {
        return Execute("INSERT INTO hypothesis_versions (hypothesis_id, version, hash, text) VALUES ('H0001', 1, 'hash', '{}')");
    }

    private static Task AddLine(string runId)
    {
        return Execute($"INSERT INTO ledger (run_id, time, hypothesis_id, hash, version, engine_version, period, status) VALUES ('{runId}', now(), 'H0001', 'hash', 1, 1, 'exploration', 'rejected')");
    }

    private static async Task Execute(string sql)
    {
        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(sql);
    }

    /// <summary>
    ///     Change add-idea-candidate-shadow, task 1.2: the tables of the journal of candidates come beside an existing journal of
    ///     ideas, empty, so the pilot is off; an event refers to its idea and a second active attempt of a pair is refused; Down
    ///     takes only them away.
    /// </summary>
    [Test]
    public async Task The_tables_of_candidates_come_empty_beside_the_ideas_and_go_back()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        const string tables = "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_name LIKE 'candidate%' ORDER BY table_name";
        var registrations = new ServiceCollection();
        PostgresRegistrar.Configure(BenchDatabase.Settings(connectionString), registrations);
        await using ServiceProvider services = registrations.BuildServiceProvider();
        using IServiceScope scope = services.CreateScope();
        IMigrationRunner runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        runner.MigrateUp(202612010201);
        var idea = Guid.NewGuid();
        await connection.ExecuteAsync(
            "INSERT INTO ideas (id, strategy_id, strategy_name, strategy_version, timeframe, symbol, side, moment, size, after_minutes, until, candle_close, labels, state) VALUES (@Id, gen_random_uuid(), 's', 1, '4h', 'BTCUSDT', 'long', now(), 100, 240, now() + interval '4 hours', 96000, ARRAY[]::text[], 'closed')",
            new { Id = idea });

        runner.MigrateUp(202612020001);

        Assert.That(await connection.QueryAsync<string>(tables), Is.EqualTo(new[] { "candidate_attempts", "candidate_days", "candidate_events", "candidate_groups", "candidate_lease", "candidate_profiles" }));
        Assert.That(await connection.ExecuteScalarAsync<int>("SELECT (SELECT count(*) FROM candidate_events) + (SELECT count(*) FROM candidate_attempts) + (SELECT count(*) FROM candidate_lease)"), Is.Zero);
        Assert.That(await connection.ExecuteScalarAsync<Guid>("SELECT id FROM ideas"), Is.EqualTo(idea));
        await connection.ExecuteAsync("INSERT INTO candidate_profiles (version, fingerprint, content) VALUES ('v1', 'f', '{}')");
        PostgresException? orphan = Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync(
            "INSERT INTO candidate_events (idea_id, profile_version, symbol, side, strategy_id, strategy_version, timeframe, moment, available_at, score, priority) VALUES (gen_random_uuid(), 'v1', 'BTCUSDT', 'long', gen_random_uuid(), 1, '4h', now(), now(), 0, 0)"));
        Assert.That(orphan!.SqlState, Is.EqualTo(PostgresErrorCodes.ForeignKeyViolation));
        await connection.ExecuteAsync("INSERT INTO candidate_groups (id, symbol, moment, profile_version, first_available_at, decided_at, reason) VALUES (gen_random_uuid(), 'BTCUSDT', now(), 'v1', now(), now(), 'admitted'), (gen_random_uuid(), 'BTCUSDT', now() - interval '4 hours', 'v1', now(), now(), 'admitted')");
        const string attempt = "INSERT INTO candidate_attempts (id, group_id, idea_id, profile_version, symbol, side, utc_day, state, quantity, reference_price, stop_price, target_price, until, decided_at, due_at, deadline) SELECT gen_random_uuid(), id, gen_random_uuid(), 'v1', 'BTCUSDT', 'long', current_date, 'waiting', 1, 100, 98, 103, now(), now(), now(), now() FROM candidate_groups";
        PostgresException? second = Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync(attempt));
        Assert.That((second!.SqlState, second.ConstraintName), Is.EqualTo((PostgresErrorCodes.UniqueViolation, "candidate_attempts_active_ux")));

        runner.MigrateDown(202612010201);

        Assert.That(await connection.QueryAsync<string>(tables), Is.Empty);
        Assert.That(await connection.ExecuteScalarAsync<Guid>("SELECT id FROM ideas"), Is.EqualTo(idea));
        await BenchDatabase.DropDatabase(connectionString);
    }

    /// <summary>
    ///     Change use-live-book-in-candidate-pilot, task 4.1: the books of the moments, the trade of the trigger and the moment
    ///     the trades were seen up to come as empty columns of the attempts before them, take a book as jsonb, and down removes
    ///     only them.
    /// </summary>
    [Test]
    public async Task The_books_and_the_trigger_trade_of_an_attempt_are_empty_columns_for_the_attempts_before_and_down_removes_them()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        const string columns = "SELECT column_name || ':' || data_type FROM information_schema.columns WHERE table_name = 'candidate_attempts' AND column_name IN ('decision_book', 'entry_book', 'exit_book', 'trigger_price', 'watched_until') ORDER BY column_name";
        var registrations = new ServiceCollection();
        PostgresRegistrar.Configure(BenchDatabase.Settings(connectionString), registrations);
        await using ServiceProvider services = registrations.BuildServiceProvider();
        using IServiceScope scope = services.CreateScope();
        IMigrationRunner runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        runner.MigrateUp(202612020002);
        await connection.ExecuteAsync("INSERT INTO candidate_profiles (version, fingerprint, content) VALUES ('v1', 'f', '{}')");
        await connection.ExecuteAsync("INSERT INTO candidate_groups (id, symbol, moment, profile_version, first_available_at, decided_at, reason) VALUES (gen_random_uuid(), 'BTCUSDT', now(), 'v1', now(), now(), 'admitted')");
        await connection.ExecuteAsync("INSERT INTO candidate_attempts (id, group_id, idea_id, profile_version, symbol, side, utc_day, state, quantity, reference_price, stop_price, target_price, until, decided_at, due_at, deadline, exit_price) SELECT gen_random_uuid(), id, gen_random_uuid(), 'v1', 'BTCUSDT', 'long', current_date, 'closed', 1, 100, 98, 103, now(), now(), now(), now(), 101.5 FROM candidate_groups");

        runner.MigrateUp(202612020003);

        Assert.That(await connection.QueryAsync<string>(columns), Is.EqualTo(new[] { "decision_book:jsonb", "entry_book:jsonb", "exit_book:jsonb", "trigger_price:numeric", "watched_until:timestamp with time zone" }));
        Assert.That(await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM candidate_attempts WHERE decision_book IS NULL AND entry_book IS NULL AND exit_book IS NULL AND trigger_price IS NULL AND watched_until IS NULL AND exit_price = 101.5"), Is.EqualTo(1));
        await connection.ExecuteAsync("UPDATE candidate_attempts SET exit_book = '{\"bids\": [[101.5, 2]], \"asks\": [[101.6, 3]]}'::jsonb, trigger_price = 101.49");
        Assert.That(await connection.ExecuteScalarAsync<decimal>("SELECT (exit_book -> 'asks' -> 0 ->> 0)::numeric FROM candidate_attempts"), Is.EqualTo(101.6m));

        runner.MigrateDown(202612020002);

        Assert.That(await connection.QueryAsync<string>(columns), Is.Empty);
        Assert.That(await connection.ExecuteScalarAsync<decimal>("SELECT exit_price FROM candidate_attempts"), Is.EqualTo(101.5m));
        await BenchDatabase.DropDatabase(connectionString);
    }

    /// <summary>
    ///     Change add-pump-events, task 2.1 (design.md, decision 6): the events of the pump keep one row per pair and moment,
    ///     the settings one row with the id 1 and none until the first save, and down removes both tables only.
    /// </summary>
    [Test]
    public async Task The_pump_tables_come_keep_one_event_per_moment_and_one_row_of_settings_and_go_back()
    {
        string connectionString = await BenchDatabase.NewDatabase();
        await using var connection = new NpgsqlConnection(connectionString);
        const string tables = "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_name LIKE 'pump%' ORDER BY table_name";
        var registrations = new ServiceCollection();
        PostgresRegistrar.Configure(BenchDatabase.Settings(connectionString), registrations);
        await using ServiceProvider services = registrations.BuildServiceProvider();
        using IServiceScope scope = services.CreateScope();
        IMigrationRunner runner = scope.ServiceProvider.GetRequiredService<IMigrationRunner>();
        runner.MigrateUp(202612030001);

        Assert.That(await connection.QueryAsync<string>(tables), Is.EqualTo(PumpTables));
        Assert.That(await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM pump_settings"), Is.Zero, "no row before the first save");
        const string pump = "INSERT INTO pump_events (symbol, moment, price, rise, turnover) VALUES ('FIGHTUSDT', '2026-12-02T16:00:00Z', 0.00402, 0.34, 2100000)";
        await connection.ExecuteAsync(pump);
        PostgresException? twice = Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync(pump));
        Assert.That(twice!.SqlState, Is.EqualTo(PostgresErrorCodes.UniqueViolation));
        PostgresException? second = Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync(
            "INSERT INTO pump_settings (id, enabled, rise_percent, window_hours, turnover_usdt, pause_hours, shown_hours, updated_at) VALUES (2, true, 30, 6, 600000, 72, 24, now())"));
        Assert.That(second!.SqlState, Is.EqualTo(PostgresErrorCodes.CheckViolation));

        runner.MigrateDown(202612020003);

        Assert.That(await connection.QueryAsync<string>(tables), Is.Empty);
        Assert.That(await TablesOf(connectionString), Does.Contain("candidate_attempts"));
        await BenchDatabase.DropDatabase(connectionString);
    }

    private static async Task<T?> Scalar<T>(string sql)
    {
        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<T>(sql);
    }
}
