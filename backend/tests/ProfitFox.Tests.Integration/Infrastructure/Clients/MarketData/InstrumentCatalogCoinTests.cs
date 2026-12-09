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

    // Decision 10: by the fields of the catalog — a contract of 1000 coins is another base coin than the coin of the spot.
    [Test]
    public void The_spot_pair_is_found_by_the_base_coin_not_by_the_symbol()
    {
        Assert.That(InstrumentCatalog.ParseCoins(Answer).Of("1000PEPEUSDT")!.Spot, Is.Null);
        Assert.That(InstrumentCatalog.ParseCoins(Answer).Of("ODDUSDT")!.Spot, Is.EqualTo(new Instrument("spot-odd", "ODDXUSDT")));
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
        Assert.That(InstrumentCatalog.Parse(Answer).Select(pair => pair.Symbol), Is.EqualTo(new[] { "1000PEPEUSDT", "ABCUSDT", "ODDUSDT", "SOLUSDT", "XYZUSDT" }));
    }
}
