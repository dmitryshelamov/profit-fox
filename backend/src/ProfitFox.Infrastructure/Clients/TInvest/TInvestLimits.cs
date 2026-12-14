namespace ProfitFox.Infrastructure.Clients.TInvest;

/// <summary>
///     The groups of the methods of T-Invest the limit of requests is counted by (change take-moex-idea-trades, design.md,
///     decision 15). The stop orders count in <see cref="Orders" />, an assumption of the adapter of v2; opening a stream is a
///     request of its group.
/// </summary>
internal enum TInvestGroup
{
    Users,
    MarketData,
    Operations,
    Orders
}

/// <summary>
///     The budgets of requests per minute of one token and one group of methods in this process, the section
///     <c>Trading:TInvest:Limits</c> of the host (change take-moex-idea-trades, design.md, decision 15). The defaults are half
///     the budgets of v2, as the token is shared by two processes, the API and the trading Worker; the real limits are named by
///     <c>GetUserTariff</c> and the headers <c>x-ratelimit-*</c> (task 12.1).
/// </summary>
internal sealed class TInvestLimits
{
    public int Users { get; set; } = 25;

    public int MarketData { get; set; } = 50;

    public int Operations { get; set; } = 50;

    public int Orders { get; set; } = 25;

    /// <summary>
    ///     The budget of the group within a minute.
    /// </summary>
    public int Of(TInvestGroup group)
    {
        return group switch
        {
            TInvestGroup.Users => Users,
            TInvestGroup.MarketData => MarketData,
            TInvestGroup.Operations => Operations,
            _ => Orders
        };
    }
}
