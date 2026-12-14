using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Domain.ValueObjects.Trades;

/// <summary>
///     The costs of a trade as fractions of its amount: the taker fee per side, the slippage per market fill, whether
///     funding payments during the hold count, and the maker fee that a fill of a limit order pays (change
///     add-position-node, design.md, decision 8). The defaults are the base rates of Bybit for perpetuals. A trade of a
///     plan pays the taker fee on both sides, the target too. A short of a share pays <see cref="ShortNightFee" /> of its
///     amount for every night it holds over (change add-moex-shares, design.md, decision 7); zero for Bybit.
/// </summary>
public sealed record TradeCosts(double TakerFee = 0.00055, double Slippage = 0.0005, bool Funding = true, double MakerFee = 0.0002, double ShortNightFee = 0)
{
    public static readonly TradeCosts Default = new TradeCosts();

    /// <summary>
    ///     The default costs of an exchange: those of Bybit, or for T-Invest the fee of <paramref name="shares" /> on both
    ///     sides, its slippage and its fee of a night, without funding.
    /// </summary>
    public static TradeCosts For(Exchange exchange, ShareCosts shares)
    {
        return exchange == Exchange.TInvest
            ? new TradeCosts(shares.Fee, shares.Slippage, Funding: false, MakerFee: shares.Fee, ShortNightFee: shares.ShortNightFee)
            : Default;
    }
}
