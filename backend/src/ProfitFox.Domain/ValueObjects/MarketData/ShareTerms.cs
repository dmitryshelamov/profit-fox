namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     The terms of a share from the catalog of the market-data service (change add-moex-shares, spec market-history
///     «Условия акции»): its <c>uid</c> at T-Invest, the name of the company (empty when the catalog has none), the lot in
///     pieces, the step of the price and whether a short is allowed — not allowed when the catalog does not say.
/// </summary>
public sealed record ShareTerms(string Uid, string Name, decimal Lot, decimal PriceStep, bool ShortEnabled);
