using Dapper;

using Npgsql;

using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Lists;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.Dapper.Repositories.Market;

/// <summary>
///     Change add-ideas-and-market, task 6.4: the snapshot of the market is written whole in one statement.
/// </summary>
[NonParallelizable]
public sealed class MarketPairRepositoryTests
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 11, 22, 14, 32, 0, TimeSpan.Zero);

    [SetUp]
    public async Task Empty()
    {
        await BenchDatabase.Reset();
    }

    [Test]
    public async Task The_831_pairs_are_written_again_and_a_pair_that_left_the_set_goes()
    {
        IMarketPairRepository pairs = BenchServices.Get<IMarketPairRepository>();
        MarketPair[] first = [.. Enumerable.Range(0, 831).Select(index => Pair($"P{index:D3}USDT", price: 1 + index, Now))];
        await pairs.ReplaceAsync(first, CancellationToken.None);

        MarketPair[] second = [.. first.Skip(1).Select(pair => pair with { Price = pair.Price * 2, UpdatedAt = Now.AddMinutes(1) })];
        await pairs.ReplaceAsync(second, CancellationToken.None);

        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        Assert.That(await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM market_pairs"), Is.EqualTo(830));
        Assert.That(await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM market_pairs WHERE symbol = 'P000USDT'"), Is.Zero);
        Assert.That(await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM market_pairs WHERE updated_at = @Now", new { Now = Now.AddMinutes(1) }), Is.EqualTo(830));
        Assert.That(await connection.ExecuteScalarAsync<decimal>("SELECT price FROM market_pairs WHERE symbol = 'P830USDT'"), Is.EqualTo(1662m));
        Assert.That(await connection.ExecuteScalarAsync<decimal?>("SELECT change_24h FROM market_pairs WHERE symbol = 'P001USDT'"), Is.Null);
    }

    /// <summary>
    ///     Change add-instrument-kind-filter, task 3.2: the kind of a pair is written with the snapshot and read back, and the
    ///     next snapshot writes the new kind (spec market-overview «Вид пары», scenario «Тип сменился»).
    /// </summary>
    [Test]
    public async Task The_kind_of_a_pair_is_written_and_read_with_the_snapshot()
    {
        IMarketPairRepository pairs = BenchServices.Get<IMarketPairRepository>();
        MarketPair btc = Pair("BTCUSDT", 97_000m, Now);
        MarketPair tsla = Pair("TSLAUSDT", 412.5m, Now) with { Kind = InstrumentKind.Stock };
        MarketPair coin = Pair("NEWUSDT", 0.5m, Now);
        await pairs.ReplaceAsync([btc, tsla, coin], CancellationToken.None);

        Assert.That((await pairs.FindAsync("TSLAUSDT", CancellationToken.None))!.Pair, Is.EqualTo(tsla));
        Assert.That((await pairs.FindAsync("BTCUSDT", CancellationToken.None))!.Pair.Kind, Is.EqualTo(InstrumentKind.Crypto));

        await pairs.ReplaceAsync([btc, tsla, coin with { Kind = InstrumentKind.Stock, UpdatedAt = Now.AddMinutes(1) }], CancellationToken.None);

        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        Assert.That(await connection.QueryAsync<(string, string)>("SELECT symbol, kind FROM market_pairs ORDER BY symbol"),
            Is.EqualTo(new[] { ("BTCUSDT", "crypto"), ("NEWUSDT", "stock"), ("TSLAUSDT", "stock") }));
        ListPage<MarketPairRow> page = await pairs.ListAsync(new MarketListQuery(new ListOrder("symbol", false, 1, 50)), CancellationToken.None);
        Assert.That(page.Items.Select(row => (row.Pair.Symbol, row.Pair.Kind)),
            Is.EqualTo(new[] { ("BTCUSDT", InstrumentKind.Crypto), ("NEWUSDT", InstrumentKind.Stock), ("TSLAUSDT", InstrumentKind.Stock) }));
    }

    /// <summary>
    ///     Change add-moex-shares, task 3.2: the row of a share is written and read with its exchange, its currency and all its
    ///     terms, without open interest and funding.
    /// </summary>
    [Test]
    public async Task The_row_of_a_share_is_written_and_read_with_all_its_terms()
    {
        IMarketPairRepository pairs = BenchServices.Get<IMarketPairRepository>();
        var sber = new MarketPair("SBER", 301.50m, -0.01m, null, 0.02m, 12_400_000_000m, null, null, null, null, Now, InstrumentKind.Moex)
        {
            Exchange = MarketExchange.TInvest,
            Share = new ShareTerms("uid-sber", "Сбер Банк", 10, 0.01m, ShortEnabled: true)
        };
        await pairs.ReplaceAsync([Pair("BTCUSDT", 97_000m, Now), sber], CancellationToken.None);

        MarketPair read = (await pairs.FindAsync("SBER", CancellationToken.None))!.Pair;

        Assert.That(read, Is.EqualTo(sber));
        Assert.That(read.Currency, Is.EqualTo("RUB"));
        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        Assert.That(await connection.QuerySingleAsync<(string, string, string)>("SELECT exchange, currency, kind FROM market_pairs WHERE symbol = 'SBER'"), Is.EqualTo(("tinvest", "RUB", "moex")));
    }

    [Test]
    public async Task A_row_of_a_pair_written_before_the_shares_is_read_with_bybit_and_USDT()
    {
        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            "INSERT INTO market_pairs (symbol, price, change_1h, change_4h, change_24h, turnover_24h, open_interest, open_interest_usdt, funding_rate, next_funding, updated_at, kind) VALUES ('ETHUSDT', 3000, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, @Now, 'crypto')",
            new { Now });

        MarketPair read = (await BenchServices.Get<IMarketPairRepository>().FindAsync("ETHUSDT", CancellationToken.None))!.Pair;

        Assert.That(read.Exchange, Is.EqualTo(MarketExchange.Bybit));
        Assert.That(read.Currency, Is.EqualTo("USDT"));
        Assert.That(read.Share, Is.Null);
    }

    /// <summary>
    ///     Change add-pump-events, task 4.1 (design.md, decision 9): the row of a pair has its last event of the pump since the
    ///     moment given, in the list and alone; without a moment no row has one.
    /// </summary>
    [Test]
    public async Task The_row_of_a_pair_has_its_last_pump_since_the_moment_given()
    {
        IMarketPairRepository pairs = BenchServices.Get<IMarketPairRepository>();
        await pairs.ReplaceAsync([Pair("BTCUSDT", 97_000m, Now), Pair("FIGHTUSDT", 0.0045m, Now), Pair("WIFUSDT", 3.1m, Now)], CancellationToken.None);
        await BenchServices.Get<IPumpEventRepository>().AddAsync(
        [
            new PumpEvent("FIGHTUSDT", Now.AddDays(-3), 0.003m, 0.31m, 700_000m),
            new PumpEvent("FIGHTUSDT", Now.AddMinutes(-12), 0.00402m, 0.34m, 2_100_000m),
            new PumpEvent("WIFUSDT", Now.AddHours(-25), 3m, 0.4m, 900_000m)
        ], CancellationToken.None);
        DateTimeOffset since = Now.AddHours(-24);

        ListPage<MarketPairRow> page = await pairs.ListAsync(new MarketListQuery(new ListOrder("symbol", false, 1, 50), PumpSince: since), CancellationToken.None);

        Assert.That(page.Items.Select(row => (row.Pair.Symbol, row.Pump)),
            Is.EqualTo(new[] { ("BTCUSDT", (PumpBadge?)null), ("FIGHTUSDT", new PumpBadge(Now.AddMinutes(-12), 0.00402m, 0.34m)), ("WIFUSDT", null) }));
        Assert.That((await pairs.FindAsync("FIGHTUSDT", CancellationToken.None, since))!.Pump, Is.EqualTo(new PumpBadge(Now.AddMinutes(-12), 0.00402m, 0.34m)));
        Assert.That((await pairs.FindAsync("FIGHTUSDT", CancellationToken.None))!.Pump, Is.Null, "no moment, no pump");
    }

    /// <summary>
    ///     Change add-pump-events, task 4.1: only the pairs with a pump since the moment, and the sort by the moment of the pump
    ///     either way with the pairs without one last (spec pump-events «Памп в списке пар»).
    /// </summary>
    [Test]
    public async Task Only_pumps_and_the_sort_by_the_pump_put_the_pairs_without_one_last()
    {
        IMarketPairRepository pairs = BenchServices.Get<IMarketPairRepository>();
        await pairs.ReplaceAsync([.. new[] { "AUSDT", "BUSDT", "CUSDT", "DUSDT", "EUSDT" }.Select(symbol => Pair(symbol, 1m, Now))], CancellationToken.None);
        await BenchServices.Get<IPumpEventRepository>().AddAsync(
        [
            new PumpEvent("BUSDT", Now.AddHours(-5), 1m, 0.3m, 600_000m),
            new PumpEvent("DUSDT", Now.AddMinutes(-3), 1m, 0.3m, 600_000m),
            new PumpEvent("EUSDT", Now.AddHours(-30), 1m, 0.3m, 600_000m)
        ], CancellationToken.None);
        DateTimeOffset since = Now.AddHours(-24);

        ListPage<MarketPairRow> only = await pairs.ListAsync(new MarketListQuery(new ListOrder("symbol", false, 1, 50), PumpsOnly: true, PumpSince: since), CancellationToken.None);
        ListPage<MarketPairRow> down = await pairs.ListAsync(new MarketListQuery(new ListOrder("pump", true, 1, 50), PumpSince: since), CancellationToken.None);
        ListPage<MarketPairRow> up = await pairs.ListAsync(new MarketListQuery(new ListOrder("pump", false, 1, 50), PumpSince: since), CancellationToken.None);

        Assert.That((only.Total, only.Items.Select(row => row.Pair.Symbol)), Is.EqualTo((2, new[] { "BUSDT", "DUSDT" })).Using<(int, IEnumerable<string>)>(Same));
        Assert.That(down.Items.Select(row => row.Pair.Symbol), Is.EqualTo(new[] { "DUSDT", "BUSDT", "AUSDT", "CUSDT", "EUSDT" }));
        Assert.That(up.Items.Select(row => row.Pair.Symbol), Is.EqualTo(new[] { "BUSDT", "DUSDT", "AUSDT", "CUSDT", "EUSDT" }));
    }

    /// <summary>
    ///     Change add-pair-window-stats, task 2.2 (design.md, decision 5): the windows of a snapshot are written and read back
    ///     by the pair alone with the same values, the empty ones empty; the list reads no windows. Change redesign-pair-page,
    ///     task 4.5: the ten windows in minutes with their net buys; the status is counted from them, not written.
    /// </summary>
    [Test]
    public async Task The_windows_of_a_pair_are_written_and_read_by_the_pair_alone()
    {
        IMarketPairRepository pairs = BenchServices.Get<IMarketPairRepository>();
        MarketPair sol = Pair("SOLUSDT", 238.42m, Now) with { Windows = Windows() };
        await pairs.ReplaceAsync([Pair("BTCUSDT", 97_000m, Now), sol], CancellationToken.None);

        MarketPair read = (await pairs.FindAsync("SOLUSDT", CancellationToken.None))!.Pair;
        ListPage<MarketPairRow> page = await pairs.ListAsync(new MarketListQuery(new ListOrder("symbol", false, 1, 50)), CancellationToken.None);

        Assert.That(read.Windows, Is.EqualTo(sol.Windows));
        Assert.That(read.Windows.Select(window => window.Minutes), Is.EqualTo(new[] { 5, 15, 30, 60, 240, 480, 720, 960, 1200, 1440 }));
        Assert.That(read.Windows.Select(window => window.Status), Is.EqualTo(sol.Windows.Select(window => window.Status)));
        Assert.That(read with { Windows = sol.Windows }, Is.EqualTo(sol), "the other fields as before");
        Assert.That(page.Items.Select(row => (row.Pair.Symbol, row.Pair.Windows.Count)), Is.EqualTo(new[] { ("BTCUSDT", 0), ("SOLUSDT", 0) }), "the list as before, without windows");
        Assert.That((await pairs.FindAsync("BTCUSDT", CancellationToken.None))!.Pair.Windows, Is.Empty, "a pair written without windows");
    }

    /// <summary>
    ///     Task 7.3 (design.md, decision 5), with the net buys of change redesign-pair-page, which divide the turnover of a
    ///     minute: the fractions of a window — the change, the share of buys, the change of open
    ///     interest — and the net buys are written rounded to 10 places; the sums are written as they are.
    /// </summary>
    [Test]
    public async Task The_fractions_of_a_window_are_written_to_10_places()
    {
        IMarketPairRepository pairs = BenchServices.Get<IMarketPairRepository>();
        PairWindow[] windows = [new PairWindow(60, 238.42m / 231.25m - 1, 1_620_000_000.123456789m, 6_900_000.5m, 1_441_000m / 2_620_001m, 4_784_000m / 4_622_000m - 1, 0.000184m) { NetBuys = 162_000_000m / 7 }];
        await pairs.ReplaceAsync([Pair("SOLUSDT", 238.42m, Now) with { Windows = windows }], CancellationToken.None);

        PairWindow read = (await pairs.FindAsync("SOLUSDT", CancellationToken.None))!.Pair.Windows.Single();

        Assert.That(
            read,
            Is.EqualTo(new PairWindow(60, 0.0310054054m, 1_620_000_000.123456789m, 6_900_000.5m, 0.5499997901m, 0.0350497620m, 0.000184m) { NetBuys = 23_142_857.1428571429m }));
    }

    /// <summary>
    ///     Change redesign-pair-page, task 4.5 (design.md, decision 5): a row written in the form of before — the windows by
    ///     their hours, without net buys — is read with the lengths in minutes and the net buys empty: in the first minute after
    ///     the deploy the snapshot in the database is of that form.
    /// </summary>
    [Test]
    public async Task A_row_with_the_windows_by_their_hours_is_read_in_minutes()
    {
        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            "INSERT INTO market_pairs (symbol, price, change_1h, change_4h, change_24h, turnover_24h, open_interest, open_interest_usdt, funding_rate, next_funding, updated_at, kind, windows) VALUES ('ETHUSDT', 3000, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, @Now, 'crypto', CAST(@Windows AS jsonb))",
            new
            {
                Now,
                Windows = """[{"hours":1,"change":0.0062,"turnover":180000000,"volume":756000,"buyShare":0.58,"openInterestChange":0.004,"fundingSum":0},{"hours":24,"change":null,"turnover":null,"volume":null,"buyShare":null,"openInterestChange":null,"fundingSum":null}]"""
            });

        MarketPair read = (await BenchServices.Get<IMarketPairRepository>().FindAsync("ETHUSDT", CancellationToken.None))!.Pair;

        Assert.That(
            read.Windows,
            Is.EqualTo(new[]
            {
                new PairWindow(60, 0.0062m, 180_000_000m, 756_000m, 0.58m, 0.004m, 0m),
                new PairWindow(1440, null, null, null, null, null, null)
            }));
        Assert.That(read.Windows.Select(window => window.NetBuys), Is.All.Null);
    }

    /// <summary>
    ///     Task 2.2: a row written before the windows — by the code of before, or before the first snapshot after the
    ///     deploy — is read with no windows.
    /// </summary>
    [Test]
    public async Task A_row_written_without_windows_is_read_with_none()
    {
        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        await connection.ExecuteAsync(
            "INSERT INTO market_pairs (symbol, price, change_1h, change_4h, change_24h, turnover_24h, open_interest, open_interest_usdt, funding_rate, next_funding, updated_at, kind) VALUES ('ETHUSDT', 3000, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, @Now, 'crypto')",
            new { Now });

        MarketPair read = (await BenchServices.Get<IMarketPairRepository>().FindAsync("ETHUSDT", CancellationToken.None))!.Pair;

        Assert.That(read.Windows, Is.Empty);
        Assert.That(await connection.ExecuteScalarAsync<string?>("SELECT windows::text FROM market_pairs WHERE symbol = 'ETHUSDT'"), Is.Null);
    }

    /// <summary>
    ///     Task 2.3 (design.md, risks): the snapshot of 1000 pairs with their windows is written in one statement about as fast
    ///     as without them; the times go to the output of the test.
    /// </summary>
    [Test]
    public async Task The_snapshot_of_1000_pairs_with_windows_is_written_in_one_statement()
    {
        IMarketPairRepository pairs = BenchServices.Get<IMarketPairRepository>();
        MarketPair[] bare = [.. Enumerable.Range(0, 1000).Select(index => Pair($"P{index:D4}USDT", price: 1 + index, Now))];
        MarketPair[] full = [.. bare.Select(pair => pair with { Windows = Windows(), UpdatedAt = Now.AddMinutes(1) })];
        await pairs.ReplaceAsync(bare, CancellationToken.None);
        await pairs.ReplaceAsync(full, CancellationToken.None);

        TimeSpan without = await Timed(() => pairs.ReplaceAsync(bare, CancellationToken.None));
        TimeSpan with = await Timed(() => pairs.ReplaceAsync(full, CancellationToken.None));
        await TestContext.Out.WriteLineAsync($"ReplaceAsync of 1000 pairs: {without.TotalMilliseconds:F0} ms without windows, {with.TotalMilliseconds:F0} ms with them");

        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        Assert.That(await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM market_pairs WHERE jsonb_array_length(windows) = 10"), Is.EqualTo(1000));
        Assert.That(with, Is.LessThan(TimeSpan.FromSeconds(5)), "well inside the minute of the scanner");
    }

    private static async Task<TimeSpan> Timed(Func<Task> write)
    {
        TimeSpan best = TimeSpan.MaxValue;
        for (int run = 0; run < 3; run++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await write();
            best = watch.Elapsed < best ? watch.Elapsed : best;
        }

        return best;
    }

    // The ten windows of SOLUSDT of the mockup, the longer ones of a pair too young for them empty.
    private static IReadOnlyList<PairWindow> Windows()
    {
        return
        [
            new PairWindow(5, 0.0004m, 3_100_000m, 13_000m, 0.61m, 0.0002m, 0m) { NetBuys = 682_000m },
            new PairWindow(15, -0.0021m, 9_400_000m, 39_400m, 0.47m, 0.0011m, 0m) { NetBuys = -564_000m },
            new PairWindow(30, 0.0033m, 21_000_000m, 88_000m, 0.52m, -0.0012m, 0m) { NetBuys = 840_000m },
            new PairWindow(60, 0.0062m, 180_000_000m, 756_000m, 0.58m, 0.004m, 0m) { NetBuys = 28_800_000m },
            new PairWindow(240, 0.0185m, 620_000_000m, 2_620_000m, 0.55m, 0.013m, 0m) { NetBuys = 62_000_000m },
            new PairWindow(480, 0.031m, 1_150_000_000m, 4_880_000m, null, 0.026m, 0.000184m),
            new PairWindow(720, 0.0204m, 1_620_000_000.123456789m, 6_900_000.5m, 0.49m, null, 0.000184m) { NetBuys = -32_400_000.0024691358m },
            new PairWindow(960, null, null, null, null, null, null),
            new PairWindow(1200, null, null, null, null, null, null),
            new PairWindow(1440, null, null, null, null, null, null)
        ];
    }

    private static bool Same((int, IEnumerable<string>) a, (int, IEnumerable<string>) b)
    {
        return a.Item1 == b.Item1 && a.Item2.SequenceEqual(b.Item2);
    }

    private static MarketPair Pair(string symbol, decimal price, DateTimeOffset at)
    {
        return new MarketPair(symbol, price, 0.01m, 0.02m, null, 1_000_000m, 24_000m, 24_000m * price, 0.0001m, at.AddHours(2), at);
    }
}
