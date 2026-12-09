namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     The instruments of the coin of a USDT perpetual (change redesign-pair-page, design.md, decision 10): the coin, the spot
///     pair of the coin quoted in USDT and the linear perpetual quoted in USDC, each null when the catalog has none.
/// </summary>
public sealed record CoinInstruments(string BaseAsset, Instrument? Spot, Instrument? UsdcPerpetual)
{
    public decimal Multiplier { get; init; } = 1;

    public decimal UsdcMultiplier { get; init; } = 1;
}
