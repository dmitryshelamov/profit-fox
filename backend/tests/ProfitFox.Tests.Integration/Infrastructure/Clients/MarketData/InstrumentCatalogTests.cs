using Microsoft.Extensions.Logging;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Infrastructure.Clients.MarketData;
using ProfitFox.Tests.Integration.MarketData;
using ProfitFox.Tests.Shared.Logging;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.MarketData;

/// <summary>
///     Spec market-history: the set of pairs is the listed linear USDT perpetuals of the catalog.
/// </summary>
public sealed class InstrumentCatalogTests
{
    // A shortened answer of GET api/instruments/bybit with one item of each kind the catalog has.
    private const string Answer =
        """
        [
          { "id": "spot-btc", "listing": { "category": "Spot", "symbol": "BTCUSDT", "quoteAsset": "USDT", "status": "Trading", "contractType": null }, "delistedAt": null },
          { "id": "linear-btc", "listing": { "category": "Linear", "symbol": "BTCUSDT", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "linear-eth", "listing": { "category": "Linear", "symbol": "ETHUSDT", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "usdc-btc", "listing": { "category": "Linear", "symbol": "BTCPERP", "quoteAsset": "USDC", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "future-btc", "listing": { "category": "Linear", "symbol": "BTCUSDT-26DEC26", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearFutures" }, "delistedAt": null },
          { "id": "gone", "listing": { "category": "Linear", "symbol": "OLDUSDT", "quoteAsset": "USDT", "status": "Closed", "contractType": "LinearPerpetual" }, "delistedAt": "2026-10-01T00:00:00+00:00" }
        ]
        """;

    [Test]
    public void Only_listed_linear_USDT_perpetuals_are_in_the_set()
    {
        IReadOnlyList<Instrument> instruments = InstrumentCatalog.Parse(Answer);

        Assert.That(instruments, Is.EqualTo(new[] { new Instrument("linear-btc", "BTCUSDT"), new Instrument("linear-eth", "ETHUSDT") }));
    }

    // Change add-instrument-kind-filter, task 2.2: the same perpetuals with the Bybit type of each, one without the field.
    private const string Typed =
        """
        [
          { "id": "linear-tsla", "listing": { "category": "Linear", "symbol": "TSLAUSDT", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual", "symbolType": "Stock" }, "delistedAt": null },
          { "id": "linear-spy", "listing": { "category": "Linear", "symbol": "SPYUSDT", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual", "symbolType": "Etf" }, "delistedAt": null },
          { "id": "linear-new", "listing": { "category": "Linear", "symbol": "NEWUSDT", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual", "symbolType": "Innovation" }, "delistedAt": null },
          { "id": "linear-btc", "listing": { "category": "Linear", "symbol": "BTCUSDT", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual", "symbolType": null }, "delistedAt": null },
          { "id": "linear-eth", "listing": { "category": "Linear", "symbol": "ETHUSDT", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "spot-tsla", "listing": { "category": "Spot", "symbol": "TSLAUSDT", "quoteAsset": "USDT", "status": "Trading", "contractType": null, "symbolType": "Stock" }, "delistedAt": null }
        ]
        """;

    [Test]
    public void Each_pair_has_the_kind_of_its_Bybit_type()
    {
        IReadOnlyList<Instrument> instruments = InstrumentCatalog.Parse(Typed);

        Assert.That(instruments, Is.EqualTo(new[]
        {
            new Instrument("linear-btc", "BTCUSDT", InstrumentKind.Crypto),
            new Instrument("linear-eth", "ETHUSDT", InstrumentKind.Crypto),
            new Instrument("linear-new", "NEWUSDT", InstrumentKind.Crypto),
            new Instrument("linear-spy", "SPYUSDT", InstrumentKind.Stock),
            new Instrument("linear-tsla", "TSLAUSDT", InstrumentKind.Stock)
        }));
    }

    [Test]
    public async Task A_listed_share_is_in_the_set_of_shares_and_not_in_the_set_of_pairs()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        var catalog = new InstrumentCatalog(server.Http, new TInvestSettings(Enabled: true));

        IReadOnlyList<Instrument> shares = await catalog.Shares(CancellationToken.None);
        IReadOnlyList<Instrument> pairs = await catalog.LinearUsdtPerpetuals(CancellationToken.None);

        Assert.That(shares.Select(share => share.Symbol), Is.EqualTo(new[] { "GAZP", "SBER" }), "ordered by ticker, the delisted share left out");
        Assert.That(shares.All(share => share is { Exchange: MarketExchange.TInvest, Kind: InstrumentKind.Moex, Currency: "RUB" }), Is.True);
        Assert.That(pairs.Select(pair => pair.Symbol), Has.None.EqualTo("SBER"));
        Assert.That(pairs.All(pair => pair is { Exchange: MarketExchange.Bybit, Currency: "USDT", Share: null }), Is.True);
    }

    [Test]
    public async Task A_share_carries_the_terms_of_the_catalog()
    {
        await using MarketDataServer server = await MarketDataServer.Start();

        IReadOnlyList<Instrument> shares = await new InstrumentCatalog(server.Http, new TInvestSettings(Enabled: true)).Shares(CancellationToken.None);

        Assert.That(shares.Single(share => share.Symbol == "SBER").Share, Is.EqualTo(new ShareTerms("uid-sber", "Сбер Банк", 10, 0.01m, ShortEnabled: true)));
    }

    [Test]
    public async Task A_share_without_a_name_or_the_flag_of_a_short_has_an_empty_name_and_no_short()
    {
        await using MarketDataServer server = await MarketDataServer.Start();

        IReadOnlyList<Instrument> shares = await new InstrumentCatalog(server.Http, new TInvestSettings(Enabled: true)).Shares(CancellationToken.None);

        Assert.That(shares.Single(share => share.Symbol == "GAZP").Share, Is.EqualTo(new ShareTerms("uid-gazp", "", 10, 0.01m, ShortEnabled: false)));
    }

    [Test]
    public async Task A_share_with_the_symbol_of_a_pair_is_left_out_with_a_warning()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.SharesCatalog = $"[ {Share("clash", "BTCUSDT", "\"tickSize\": 1, \"quantityStep\": 1")}, {Share("sber", "SBER", "\"tickSize\": 0.01, \"quantityStep\": 10")} ]";
        var log = new ListLogger();

        IReadOnlyList<Instrument> shares = await new InstrumentCatalog(server.Http, new TInvestSettings(Enabled: true), log).Shares(CancellationToken.None);

        Assert.That(shares.Select(share => share.Symbol), Is.EqualTo(new[] { "SBER" }));
        Assert.That(log.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message), Has.Some.Contains("BTCUSDT"));
    }

    [Test]
    public async Task A_share_without_the_name_and_the_flag_fields_has_an_empty_name_and_no_short()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.SharesCatalog =
            """
            [ { "id": "vtbr", "listing": { "exchange": "tinvest", "uid": "uid-vtbr", "ticker": "VTBR", "rules": { "tickSize": 0.005, "quantityStep": 1 } }, "firstSeenAt": "2026-03-01T00:00:00+00:00", "delistedAt": null } ]
            """;

        IReadOnlyList<Instrument> shares = await new InstrumentCatalog(server.Http, new TInvestSettings(Enabled: true)).Shares(CancellationToken.None);

        Assert.That(shares.Single().Share, Is.EqualTo(new ShareTerms("uid-vtbr", "", 1, 0.005m, ShortEnabled: false)));
    }

    // Change add-moex-shares, second round, finding 1: the lot and the step of the price are never guessed.
    [TestCase("\"tickSize\": 0.01", "the lot")]
    [TestCase("\"tickSize\": 0.01, \"quantityStep\": 0", "the lot")]
    [TestCase("\"quantityStep\": 10", "the step of the price")]
    [TestCase("\"tickSize\": 0, \"quantityStep\": 10", "the step of the price")]
    [TestCase("\"tickSize\": -0.01, \"quantityStep\": 10", "the step of the price")]
    [TestCase("\"tickSize\": \"0.01\", \"quantityStep\": 10", "the step of the price")]
    public async Task A_share_without_a_positive_lot_or_step_of_the_price_is_left_out_with_a_warning(string rules, string missing)
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.SharesCatalog = $"[ {Share("bad", "BADS", rules)}, {Share("sber", "SBER", "\"tickSize\": 0.01, \"quantityStep\": 10")} ]";
        var log = new ListLogger();

        IReadOnlyList<Instrument> shares = await new InstrumentCatalog(server.Http, new TInvestSettings(Enabled: true), log).Shares(CancellationToken.None);

        Assert.That(shares.Select(share => share.Symbol), Is.EqualTo(new[] { "SBER" }));
        Assert.That(log.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message), Has.Some.Contains("BADS").And.Some.Contains(missing));
    }

    [Test]
    public async Task A_share_without_a_uid_is_left_out_with_a_warning()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.SharesCatalog =
            """
            [ { "id": "nouid", "listing": { "exchange": "tinvest", "uid": null, "ticker": "NOUID", "rules": { "tickSize": 0.01, "quantityStep": 1 }, "name": "Без uid", "shortEnabled": true }, "firstSeenAt": "2026-03-01T00:00:00+00:00", "delistedAt": null } ]
            """;
        var log = new ListLogger();

        IReadOnlyList<Instrument> shares = await new InstrumentCatalog(server.Http, new TInvestSettings(Enabled: true), log).Shares(CancellationToken.None);

        Assert.That(shares, Is.Empty);
        Assert.That(log.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message), Has.Some.Contains("NOUID").And.Some.Contains("uid"));
    }

    [Test]
    public async Task The_rules_name_and_flag_at_the_top_of_an_item_are_not_read()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.SharesCatalog =
            """
            [ { "id": "top", "name": "Сверху", "shortEnabled": true, "listing": { "exchange": "tinvest", "uid": "uid-top", "ticker": "TOPS" }, "rules": { "tickSize": 0.01, "quantityStep": 10 }, "delistedAt": null } ]
            """;
        var log = new ListLogger();

        IReadOnlyList<Instrument> shares = await new InstrumentCatalog(server.Http, new TInvestSettings(Enabled: true), log).Shares(CancellationToken.None);

        Assert.That(shares, Is.Empty, "no lot 1 and no step 0 in place of the rules of the listing");
        Assert.That(log.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message), Has.Some.Contains("TOPS"));
    }

    [Test]
    public async Task An_item_of_another_exchange_is_not_a_share()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.SharesCatalog = $"[ {Share("sber", "SBER", "\"tickSize\": 0.01, \"quantityStep\": 10").Replace("\"tinvest\"", "\"bybit\"", StringComparison.Ordinal)} ]";

        IReadOnlyList<Instrument> shares = await new InstrumentCatalog(server.Http, new TInvestSettings(Enabled: true)).Shares(CancellationToken.None);

        Assert.That(shares, Is.Empty);
    }

    [Test]
    public async Task With_the_shares_off_the_set_is_empty_and_the_catalog_of_shares_is_not_asked()
    {
        await using MarketDataServer server = await MarketDataServer.Start();

        IReadOnlyList<Instrument> off = await new InstrumentCatalog(server.Http, new TInvestSettings()).Shares(CancellationToken.None);
        IReadOnlyList<Instrument> without = await new InstrumentCatalog(server.Http).Shares(CancellationToken.None);

        Assert.That(off, Is.Empty);
        Assert.That(without, Is.Empty);
        Assert.That(server.Data.SharesCatalogReads, Is.Zero);
    }

    [Test]
    public async Task A_changed_ticker_leaves_the_set_and_the_new_one_comes()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        var catalog = new InstrumentCatalog(server.Http, new TInvestSettings(Enabled: true));
        server.Data.SharesCatalog = $"[ {Share("tcs", "TCSG", "\"tickSize\": 0.5, \"quantityStep\": 1")} ]";
        IReadOnlyList<Instrument> before = await catalog.Shares(CancellationToken.None);

        server.Data.SharesCatalog = $"[ {Share("tcs", "T", "\"tickSize\": 0.5, \"quantityStep\": 1").Replace("uid-T", "uid-TCSG", StringComparison.Ordinal)} ]";
        IReadOnlyList<Instrument> after = await catalog.Shares(CancellationToken.None);

        Assert.That(before.Select(share => share.Symbol), Is.EqualTo(new[] { "TCSG" }));
        Assert.That(after.Select(share => share.Symbol), Is.EqualTo(new[] { "T" }));
    }

    [Test]
    public async Task A_new_lot_comes_with_the_next_read_of_the_catalog()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        var catalog = new InstrumentCatalog(server.Http, new TInvestSettings(Enabled: true));
        await catalog.Shares(CancellationToken.None);

        server.Data.SharesCatalog = server.Data.SharesCatalog.Replace("\"ticker\": \"SBER\", \"rules\": { \"tickSize\": 0.01, \"quantityStep\": 10", "\"ticker\": \"SBER\", \"rules\": { \"tickSize\": 0.01, \"quantityStep\": 100", StringComparison.Ordinal);
        IReadOnlyList<Instrument> read = await catalog.Shares(CancellationToken.None);

        Assert.That(read.Single(share => share.Symbol == "SBER").Share!.Lot, Is.EqualTo(100m));
    }

    // Third round, finding N4: an answer of the catalog of shares the client cannot read is the catalog that did not answer,
    // and one item that cannot be read is left out with a warning — neither is an error of the bench.
    [Test]
    public async Task A_share_without_an_id_is_left_out_with_a_warning()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        string noId = Share("x", "NOID", "\"tickSize\": 0.01, \"quantityStep\": 1").Replace("\"id\": \"x\", ", "", StringComparison.Ordinal);
        string nullId = Share("x", "NULLID", "\"tickSize\": 0.01, \"quantityStep\": 1").Replace("\"id\": \"x\"", "\"id\": null", StringComparison.Ordinal);
        string numberId = Share("x", "NUMID", "\"tickSize\": 0.01, \"quantityStep\": 1").Replace("\"id\": \"x\"", "\"id\": 7", StringComparison.Ordinal);
        server.Data.SharesCatalog = $"[ {noId}, {nullId}, {numberId}, {Share("sber", "SBER", "\"tickSize\": 0.01, \"quantityStep\": 10")} ]";
        var log = new ListLogger();

        IReadOnlyList<Instrument> shares = await new InstrumentCatalog(server.Http, new TInvestSettings(Enabled: true), log).Shares(CancellationToken.None);

        Assert.That(shares.Select(share => share.Symbol), Is.EqualTo(new[] { "SBER" }));
        string[] warnings = [.. log.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message)];
        Assert.That(warnings, Has.Some.Contains("NOID").And.Some.Contains("NULLID").And.Some.Contains("NUMID"));
        Assert.That(warnings, Has.All.Contains("id"));
    }

    [Test]
    public async Task An_item_of_the_catalog_of_shares_that_is_not_an_object_or_has_numbers_out_of_range_is_left_out()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.SharesCatalog = $"[ 7, null, \"text\", [], {{ \"listing\": 5 }}, {Share("huge", "HUGE", "\"tickSize\": 1e400, \"quantityStep\": 1")}, {Share("sber", "SBER", "\"tickSize\": 0.01, \"quantityStep\": 10")} ]";
        var log = new ListLogger();

        IReadOnlyList<Instrument> shares = await new InstrumentCatalog(server.Http, new TInvestSettings(Enabled: true), log).Shares(CancellationToken.None);

        Assert.That(shares.Select(share => share.Symbol), Is.EqualTo(new[] { "SBER" }));
        Assert.That(log.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message), Has.Some.Contains("HUGE"));
    }

    [TestCase("{ \"items\": [] }", TestName = "An_answer_of_the_catalog_of_shares_that_is_an_object_is_the_catalog_that_did_not_answer")]
    [TestCase("[ { \"id\": \"sber\", ", TestName = "An_answer_of_the_catalog_of_shares_cut_short_is_the_catalog_that_did_not_answer")]
    [TestCase("<html>bad gateway</html>", TestName = "An_answer_of_the_catalog_of_shares_that_is_not_JSON_is_the_catalog_that_did_not_answer")]
    [TestCase("", TestName = "An_empty_answer_of_the_catalog_of_shares_is_the_catalog_that_did_not_answer")]
    [TestCase("null", TestName = "An_answer_null_of_the_catalog_of_shares_is_the_catalog_that_did_not_answer")]
    public async Task A_malformed_answer_of_the_catalog_of_shares_is_unavailable(string answer)
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.SharesCatalog = answer;
        var catalog = new InstrumentCatalog(server.Http, new TInvestSettings(Enabled: true));

        Assert.That(async () => await catalog.Shares(["BTCUSDT"], CancellationToken.None), Throws.TypeOf<HistoryUnavailableException>());
    }

    [TestCase("{ \"items\": [] }", TestName = "An_answer_of_the_catalog_of_Bybit_that_is_an_object_is_the_catalog_that_did_not_answer")]
    [TestCase("[ { \"id\": \"btc\", ", TestName = "An_answer_of_the_catalog_of_Bybit_cut_short_is_the_catalog_that_did_not_answer")]
    [TestCase("<html>bad gateway</html>", TestName = "An_answer_of_the_catalog_of_Bybit_that_is_not_JSON_is_the_catalog_that_did_not_answer")]
    public async Task A_malformed_answer_of_the_catalog_of_Bybit_is_unavailable(string answer)
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Catalog = answer;
        var catalog = new InstrumentCatalog(server.Http);

        Assert.That(async () => await catalog.LinearUsdtPerpetuals(CancellationToken.None), Throws.TypeOf<HistoryUnavailableException>());
    }

    [Test]
    public async Task An_item_of_the_catalog_of_Bybit_that_cannot_be_read_is_left_out_and_the_pairs_are_as_before()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        string good = Answer.Trim()[1..^1];
        server.Data.Catalog =
            $$"""
            [
              7,
              { "id": "no-listing", "delistedAt": null },
              { "listing": { "category": "Linear", "symbol": "NOIDUSDT", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
              { "id": "no-symbol", "listing": { "category": "Linear", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
              {{good}}
            ]
            """;
        var log = new ListLogger();

        IReadOnlyList<Instrument> pairs = await new InstrumentCatalog(server.Http, logger: log).LinearUsdtPerpetuals(CancellationToken.None);

        Assert.That(pairs, Is.EqualTo(InstrumentCatalog.Parse(Answer)), "the good items give the pairs they gave");
        string[] warnings = [.. log.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message)];
        Assert.That(warnings, Has.Some.Contains("NOIDUSDT").And.Some.Contains("no-symbol"));
    }

    [Test]
    public async Task A_good_answer_of_the_catalog_of_Bybit_writes_no_warning()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Catalog = Answer;
        var log = new ListLogger();

        IReadOnlyList<Instrument> pairs = await new InstrumentCatalog(server.Http, logger: log).LinearUsdtPerpetuals(CancellationToken.None);

        Assert.That(pairs.Select(pair => (pair.Id, pair.Symbol)), Is.EqualTo(new[] { ("linear-btc", "BTCUSDT"), ("linear-eth", "ETHUSDT") }));
        Assert.That(log.Entries, Is.Empty);
    }

    // An item of GET api/instruments/tinvest in the shape of the real service with the given rules.
    private static string Share(string id, string ticker, string rules)
    {
        return $$"""{ "id": "{{id}}", "listing": { "exchange": "tinvest", "uid": "uid-{{ticker}}", "ticker": "{{ticker}}", "rules": { {{rules}} }, "name": "{{ticker}}", "shortEnabled": true }, "firstSeenAt": "2026-03-01T00:00:00+00:00", "delistedAt": null }""";
    }
}
