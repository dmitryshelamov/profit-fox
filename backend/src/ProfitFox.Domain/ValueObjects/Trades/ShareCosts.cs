namespace ProfitFox.Domain.ValueObjects.Trades;

/// <summary>
///     The default costs of a trade of a share (change add-moex-shares, design.md, decision 7; the settings
///     <c>Costs:TInvest</c>): the fee of each side, the slippage of each market fill and the fee of a night of a short, as
///     fractions of the amount. The tariff «Трейдер» of T-Invest by default, not checked against the tariff of the owner.
/// </summary>
public sealed record ShareCosts(double Fee = 0.0005, double Slippage = 0.0005, double ShortNightFee = 0.0007)
{
    public static readonly ShareCosts Default = new ShareCosts();
}
