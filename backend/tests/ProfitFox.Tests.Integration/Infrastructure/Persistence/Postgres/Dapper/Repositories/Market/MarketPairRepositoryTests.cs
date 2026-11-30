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

    private static MarketPair Pair(string symbol, decimal price, DateTimeOffset at)
    {
        return new MarketPair(symbol, price, 0.01m, 0.02m, null, 1_000_000m, 24_000m, 24_000m * price, 0.0001m, at.AddHours(2), at);
    }
}
