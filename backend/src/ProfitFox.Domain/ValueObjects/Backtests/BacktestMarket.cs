using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Domain.ValueObjects.Backtests;

/// <summary>
///     What a check of a backtest knows of the shares (change add-moex-shares, design.md, decision 10): whether they are on,
///     the tickers of the set of shares, their default costs and the start of their history.
/// </summary>
public sealed record BacktestMarket(bool SharesEnabled, IReadOnlyCollection<string> Shares, ShareCosts Costs, DateTimeOffset SharesStart)
{
    /// <summary>
    ///     The shares off: every run is of pairs.
    /// </summary>
    public static readonly BacktestMarket PairsOnly = new BacktestMarket(SharesEnabled: false, [], ShareCosts.Default, HistoryPeriod.DataStart);
}
