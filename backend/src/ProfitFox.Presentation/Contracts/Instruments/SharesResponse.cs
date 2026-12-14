namespace ProfitFox.Presentation.Contracts.Instruments;

/// <summary>
///     The shares of MOEX for the form of a run (change add-moex-shares): whether they are on, the default fee of each side
///     and fee of a night of a short as fractions, and the shares by ticker with the names of their companies.
/// </summary>
public sealed record SharesResponse(bool Enabled, double Fee, double ShortNightFee, IReadOnlyList<ShareResponse> Shares);

/// <summary>
///     A share of the set of shares: its id in the market-data catalog, its ticker and the name of its company.
/// </summary>
public sealed record ShareResponse(string Id, string Symbol, string Name);
