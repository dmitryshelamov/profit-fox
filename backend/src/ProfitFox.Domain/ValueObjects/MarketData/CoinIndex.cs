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
    // The multipliers of the contracts of many coins (review of group 9), the longest prefix first, then the suffix:
    // 1000000MOG, 10000SATS, 1000PEPE, 10… and SHIB1000.
    private static readonly (string Part, decimal Multiplier, bool Prefix)[] Multipliers =
    [
        ("1000000", 1_000_000, true),
        ("10000", 10_000, true),
        ("1000", 1_000, true),
        ("10", 10, true),
        ("1000", 1_000, false)
    ];

    /// <summary>
    ///     The listed instruments.
    /// </summary>
    public IReadOnlyList<CoinListing> Listed => listed;

    /// <summary>
    ///     The instruments of the coin of the USDT perpetual <paramref name="symbol" />: the listed spot pair of its base coin
    ///     quoted in USDT — or, without one, of that coin without its multiplier (review of group 9) — and the listed linear
    ///     perpetual quoted in USDC of the base of the contract or of the coin; null when the symbol is no listed USDT
    ///     perpetual. Whether the spot found is that of the coin is told by its price, which the catalog does not know.
    /// </summary>
    public CoinInstruments? Of(string symbol)
    {
        if (listed.FirstOrDefault(item => item.Symbol == symbol && item.IsPerpetual && item.Quote == "USDT") is not { } pair)
        {
            return null;
        }

        string coin = pair.Base;
        decimal multiplier = 1;
        CoinListing? spot = SpotOf(pair.Base);
        List<(string Coin, decimal Multiplier)> stripped = [.. Stripped(pair.Base)];
        if (spot is null && stripped.FirstOrDefault(candidate => SpotOf(candidate.Coin) is not null) is { Coin: not null } found)
        {
            (coin, multiplier, spot) = (found.Coin, found.Multiplier, SpotOf(found.Coin));
        }

        CoinListing? usdc = UsdcOf(pair.Base);
        decimal usdcMultiplier = multiplier;
        if (usdc is null)
        {
            // The perpetual in USDC of the coin without the multiplier: of the coin of the spot, or of the first coin that has one.
            (string Coin, decimal Multiplier)? byCoin = multiplier > 1 ? (coin, multiplier) : stripped.FirstOrDefault(candidate => UsdcOf(candidate.Coin) is not null) is { Coin: not null } first ? first : null;
            if (byCoin is { } other && UsdcOf(other.Coin) is { } listedUsdc)
            {
                (usdc, usdcMultiplier) = (listedUsdc, 1);
                if (multiplier == 1)
                {
                    (coin, multiplier) = other;
                }
            }
        }

        return new CoinInstruments(coin, spot?.Instrument, usdc?.Instrument) { Multiplier = multiplier, UsdcMultiplier = usdc is null ? 1 : usdcMultiplier };
    }

    private CoinListing? SpotOf(string coin)
    {
        return listed.FirstOrDefault(item => item.Base == coin && item.Category == "Spot" && item.Quote == "USDT");
    }

    private CoinListing? UsdcOf(string coin)
    {
        return listed.FirstOrDefault(item => item.Base == coin && item.IsPerpetual && item.Quote == "USDC");
    }

    // The coins a base coin may be without its multiplier, with the multiplier.
    private static IEnumerable<(string Coin, decimal Multiplier)> Stripped(string coin)
    {
        foreach ((string part, decimal multiplier, bool prefix) in Multipliers)
        {
            if (coin.Length > part.Length && (prefix ? coin.StartsWith(part, StringComparison.Ordinal) : coin.EndsWith(part, StringComparison.Ordinal)))
            {
                yield return (prefix ? coin[part.Length..] : coin[..^part.Length], multiplier);
            }
        }
    }
}
