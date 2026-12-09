namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     A listed instrument of the catalog of Bybit with the fields a coin is matched by (change redesign-pair-page, design.md,
///     decision 10): its category, the type of its contract, its quote and its base coin.
/// </summary>
public sealed record CoinListing(string Id, string Symbol, string Category, string? Contract, string Quote, string Base)
{
    /// <summary>
    ///     Whether it is a linear perpetual.
    /// </summary>
    public bool IsPerpetual => Category == "Linear" && Contract == "LinearPerpetual";

    /// <summary>
    ///     The instrument of the listing.
    /// </summary>
    public Instrument Instrument => new Instrument(Id, Symbol);
}

/// <summary>
///     The listed instruments of the catalog of Bybit by which the coin of a USDT perpetual is found (change
///     redesign-pair-page, design.md, decision 10): read once and kept for all pairs.
/// </summary>
public sealed class CoinIndex(IReadOnlyList<CoinListing> listed)
{
    /// <summary>
    ///     The listed instruments.
    /// </summary>
    public IReadOnlyList<CoinListing> Listed => listed;

    /// <summary>
    ///     The instruments of the coin of the USDT perpetual <paramref name="symbol" />: the listed spot pair of its base coin
    ///     quoted in USDT and the listed linear perpetual quoted in USDC; null when the symbol is no listed USDT perpetual.
    /// </summary>
    public CoinInstruments? Of(string symbol)
    {
        if (listed.FirstOrDefault(item => item.Symbol == symbol && item.IsPerpetual && item.Quote == "USDT") is not { } pair)
        {
            return null;
        }

        CoinListing? spot = listed.FirstOrDefault(item => item.Base == pair.Base && item.Category == "Spot" && item.Quote == "USDT");
        CoinListing? usdc = listed.FirstOrDefault(item => item.Base == pair.Base && item.IsPerpetual && item.Quote == "USDC");
        return new CoinInstruments(pair.Base, spot?.Instrument, usdc?.Instrument);
    }
}
