namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     The instruments of the coin of a USDT perpetual (change redesign-pair-page, design.md, decision 10): the coin — the base
///     coin of the contract, or that coin without its multiplier when the spot or the USDC perpetual is found by it —, the
///     spot pair of the coin quoted in USDT and the linear perpetual quoted in USDC, each null when the catalog has none.
/// </summary>
public sealed record CoinInstruments(string BaseAsset, Instrument? Spot, Instrument? UsdcPerpetual)
{
    /// <summary>
    ///     How many coins one unit of the USDT contract holds: 1000 for <c>1000PEPEUSDT</c>, 1 for a contract of one coin.
    /// </summary>
    public decimal Multiplier { get; init; } = 1;

    /// <summary>
    ///     How many coins one unit of the USDC perpetual holds: as many as the contract when it is found by the base of the
    ///     contract, 1 when it is found by the coin.
    /// </summary>
    public decimal UsdcMultiplier { get; init; } = 1;
}
