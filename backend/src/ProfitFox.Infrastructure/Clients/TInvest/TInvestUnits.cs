using Tinkoff.InvestApi.V1;

namespace ProfitFox.Infrastructure.Clients.TInvest;

/// <summary>
///     The conversions between the quantities of the bench, always in shares, and those of the broker, which tells some in
///     shares and some in lots (change take-moex-idea-trades, design.md, decision 1). v2 erred exactly here by multiplying the
///     trades of the stream by the lot, so each source has a function of its own, named by the source.
/// </summary>
internal static class TInvestUnits
{
    /// <summary>
    ///     A trade of <c>OrderStateStream</c>: <c>OrderTrade.quantity</c> is already in shares.
    /// </summary>
    public static decimal SharesOfStreamTrade(long quantity)
    {
        return quantity;
    }

    /// <summary>
    ///     A stage of <c>GetOrderState</c>: <c>OrderStage.quantity</c> is in lots.
    /// </summary>
    public static decimal SharesOfStage(long lots, decimal lot)
    {
        return lots * lot;
    }

    /// <summary>
    ///     <c>lots_executed</c> of an order, in the stream and in <c>GetOrderState</c>: in lots.
    /// </summary>
    public static decimal SharesOfLotsExecuted(long lots, decimal lot)
    {
        return lots * lot;
    }

    /// <summary>
    ///     The lots of a quantity in shares for an order or a stop order: the shares divided by the lot.
    /// </summary>
    /// <exception cref="ArgumentException">The quantity is not a whole number of lots, or the lot is not above zero.</exception>
    public static long LotsOfShares(decimal shares, decimal lot)
    {
        if (lot <= 0m)
        {
            throw new ArgumentException("The lot is not above zero.", nameof(lot));
        }

        decimal lots = shares / lot;
        if (lots != decimal.Truncate(lots))
        {
            throw new ArgumentException($"{shares} shares are not a whole number of lots of {lot}.", nameof(shares));
        }

        return (long)lots;
    }

    /// <summary>
    ///     A price of the broker: its units and its billionths.
    /// </summary>
    public static decimal Of(Quotation? quotation)
    {
        return quotation is null ? 0m : quotation.Units + (quotation.Nano / 1_000_000_000m);
    }

    /// <summary>
    ///     An amount of money of the broker: its units and its billionths.
    /// </summary>
    public static decimal Of(MoneyValue? money)
    {
        return money is null ? 0m : money.Units + (money.Nano / 1_000_000_000m);
    }

    /// <summary>
    ///     A price for the broker.
    /// </summary>
    public static Quotation Quote(decimal value)
    {
        long units = (long)decimal.Truncate(value);
        return new Quotation { Units = units, Nano = (int)decimal.Round((value - units) * 1_000_000_000m) };
    }
}
