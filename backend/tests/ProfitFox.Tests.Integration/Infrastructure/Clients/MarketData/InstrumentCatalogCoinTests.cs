using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Infrastructure.Clients.MarketData;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.MarketData;

/// <summary>
///     Change redesign-pair-page, task 9.1 (design.md, decision 10): by the USDT perpetual of a pair the catalog finds the
///     spot pair of the same coin quoted in USDT and the linear perpetual quoted in USDC — by the fields of the catalog, the
///     base coin, the quote, the category and the type of the contract, not by the symbol.
/// </summary>
public sealed class InstrumentCatalogCoinTests
{
    private const string Answer =
        """
        [
          { "id": "sol", "listing": { "category": "Linear", "symbol": "SOLUSDT", "baseAsset": "SOL", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "spot-sol", "listing": { "category": "Spot", "symbol": "SOLUSDT", "baseAsset": "SOL", "quoteAsset": "USDT", "status": "Trading", "contractType": null }, "delistedAt": null },
          { "id": "spot-sol-usdc", "listing": { "category": "Spot", "symbol": "SOLUSDC", "baseAsset": "SOL", "quoteAsset": "USDC", "status": "Trading", "contractType": null }, "delistedAt": null },
          { "id": "usdc-sol", "listing": { "category": "Linear", "symbol": "SOLPERP", "baseAsset": "SOL", "quoteAsset": "USDC", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "future-sol", "listing": { "category": "Linear", "symbol": "SOL-26DEC26", "baseAsset": "SOL", "quoteAsset": "USDC", "status": "Trading", "contractType": "LinearFutures" }, "delistedAt": null },
          { "id": "xyz", "listing": { "category": "Linear", "symbol": "XYZUSDT", "baseAsset": "XYZ", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "spot-xyz", "listing": { "category": "Spot", "symbol": "XYZUSDT", "baseAsset": "XYZ", "quoteAsset": "USDT", "status": "Trading", "contractType": null }, "delistedAt": null },
          { "id": "abc", "listing": { "category": "Linear", "symbol": "ABCUSDT", "baseAsset": "ABC", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "spot-abc", "listing": { "category": "Spot", "symbol": "ABCUSDT", "baseAsset": "ABC", "quoteAsset": "USDT", "status": "Closed", "contractType": null }, "delistedAt": "2026-10-01T00:00:00+00:00" },
          { "id": "pepe", "listing": { "category": "Linear", "symbol": "1000PEPEUSDT", "baseAsset": "1000PEPE", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "spot-pepe", "listing": { "category": "Spot", "symbol": "PEPEUSDT", "baseAsset": "PEPE", "quoteAsset": "USDT", "status": "Trading", "contractType": null }, "delistedAt": null },
          { "id": "shib", "listing": { "category": "Linear", "symbol": "SHIB1000USDT", "baseAsset": "SHIB1000", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "spot-shib", "listing": { "category": "Spot", "symbol": "SHIBUSDT", "baseAsset": "SHIB", "quoteAsset": "USDT", "status": "Trading", "contractType": null }, "delistedAt": null },
          { "id": "sats", "listing": { "category": "Linear", "symbol": "10000SATSUSDT", "baseAsset": "10000SATS", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "spot-sats", "listing": { "category": "Spot", "symbol": "SATSUSDT", "baseAsset": "SATS", "quoteAsset": "USDT", "status": "Trading", "contractType": null }, "delistedAt": null },
          { "id": "inch", "listing": { "category": "Linear", "symbol": "1INCHUSDT", "baseAsset": "1INCH", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "spot-inch", "listing": { "category": "Spot", "symbol": "1INCHUSDT", "baseAsset": "1INCH", "quoteAsset": "USDT", "status": "Trading", "contractType": null }, "delistedAt": null },
          { "id": "usdc-pepe", "listing": { "category": "Linear", "symbol": "PEPEPERP", "baseAsset": "PEPE", "quoteAsset": "USDC", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "bonk", "listing": { "category": "Linear", "symbol": "1000BONKUSDT", "baseAsset": "1000BONK", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "spot-bonk", "listing": { "category": "Spot", "symbol": "BONKUSDT", "baseAsset": "BONK", "quoteAsset": "USDT", "status": "Trading", "contractType": null }, "delistedAt": null },
          { "id": "usdc-bonk", "listing": { "category": "Linear", "symbol": "1000BONKPERP", "baseAsset": "1000BONK", "quoteAsset": "USDC", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "odd", "listing": { "category": "Linear", "symbol": "ODDUSDT", "baseAsset": "ODD", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null },
          { "id": "spot-odd", "listing": { "category": "Spot", "symbol": "ODDXUSDT", "baseAsset": "ODD", "quoteAsset": "USDT", "status": "Trading", "contractType": null }, "delistedAt": null }
        ]
        """;

    [Test]
    public void The_usdt_perpetual_finds_the_spot_pair_and_the_usdc_perpetual_of_its_coin()
    {
        CoinInstruments? coin = InstrumentCatalog.ParseCoins(Answer).Of("SOLUSDT");

        Assert.That(coin, Is.EqualTo(new CoinInstruments("SOL", new Instrument("spot-sol", "SOLUSDT"), new Instrument("usdc-sol", "SOLPERP"))));
    }

    [Test]
    public void A_coin_without_a_usdc_perpetual_has_its_spot_pair_only()
    {
        Assert.That(InstrumentCatalog.ParseCoins(Answer).Of("XYZUSDT"), Is.EqualTo(new CoinInstruments("XYZ", new Instrument("spot-xyz", "XYZUSDT"), null)));
    }

    [Test]
    public void A_coin_whose_spot_pair_is_delisted_has_no_spot()
    {
        Assert.That(InstrumentCatalog.ParseCoins(Answer).Of("ABCUSDT"), Is.EqualTo(new CoinInstruments("ABC", null, null)));
    }

    // Decision 10: by the fields of the catalog, not by the symbol.
    [Test]
    public void The_spot_pair_is_found_by_the_base_coin_not_by_the_symbol()
    {
        Assert.That(InstrumentCatalog.ParseCoins(Answer).Of("ODDUSDT")!.Spot, Is.EqualTo(new Instrument("spot-odd", "ODDXUSDT")));
    }

    // Review of group 9: a contract of 1000 coins finds the spot of the coin without the multiplier, and the perpetual in
    // USDC of the coin itself; its coin is that of the spot.
    [Test]
    public void A_contract_of_1000_coins_finds_the_spot_of_the_coin_with_a_multiplier_of_1000()
    {
        CoinInstruments? coin = InstrumentCatalog.ParseCoins(Answer).Of("1000PEPEUSDT");

        Assert.That(coin, Is.EqualTo(new CoinInstruments("PEPE", new Instrument("spot-pepe", "PEPEUSDT"), new Instrument("usdc-pepe", "PEPEPERP")) { Multiplier = 1000, UsdcMultiplier = 1 }));
    }

    [TestCase("SHIB1000USDT", "SHIB", "spot-shib", "SHIBUSDT", 1000, TestName = "SHIB1000 is SHIB")]
    [TestCase("10000SATSUSDT", "SATS", "spot-sats", "SATSUSDT", 10000, TestName = "10000SATS is SATS")]
    [TestCase("1INCHUSDT", "1INCH", "spot-inch", "1INCHUSDT", 1, TestName = "1INCH keeps its spot")]
    public void The_multiplier_comes_off_the_start_or_the_end_of_the_base_coin(string symbol, string name, string spotId, string spotSymbol, int multiplier)
    {
        CoinInstruments? coin = InstrumentCatalog.ParseCoins(Answer).Of(symbol);

        Assert.That((coin!.BaseAsset, coin.Spot, coin.Multiplier), Is.EqualTo((name, new Instrument(spotId, spotSymbol), (decimal)multiplier)));
    }

    // The perpetual in USDC of the base of the contract itself holds as many coins as the contract.
    [Test]
    public void A_usdc_perpetual_of_the_base_of_the_contract_holds_as_many_coins_as_the_contract()
    {
        CoinInstruments? coin = InstrumentCatalog.ParseCoins(Answer).Of("1000BONKUSDT");

        Assert.That(coin, Is.EqualTo(new CoinInstruments("BONK", new Instrument("spot-bonk", "BONKUSDT"), new Instrument("usdc-bonk", "1000BONKPERP")) { Multiplier = 1000, UsdcMultiplier = 1000 }));
    }

    [Test]
    public void A_symbol_that_is_no_usdt_perpetual_has_no_coin()
    {
        Assert.That(InstrumentCatalog.ParseCoins(Answer).Of("SOLPERP"), Is.Null);
        Assert.That(InstrumentCatalog.ParseCoins(Answer).Of("NOSUCHUSDT"), Is.Null);
    }

    // Task 9.2: the set of pairs reads the same answer as before.
    [Test]
    public void The_set_of_pairs_is_as_before()
    {
        Assert.That(InstrumentCatalog.Parse(Answer).Select(pair => pair.Symbol), Is.EqualTo(new[] { "10000SATSUSDT", "1000BONKUSDT", "1000PEPEUSDT", "1INCHUSDT", "ABCUSDT", "ODDUSDT", "SHIB1000USDT", "SOLUSDT", "XYZUSDT" }));
    }
}
