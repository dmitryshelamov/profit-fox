using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Domain.ValueObjects.Backtests;

/// <summary>
///     The checked settings of a backtest (spec strategy-backtest «Настройки прогона»): the values of the parameters that
///     were given, in the order of the graph; the timeframes; history from <see cref="Start" /> to <see cref="End" />, the
///     end not included, both at the start of a UTC day; the pairs by symbol, or null for every listed pair; and the fees. A
///     run of shares (change add-moex-shares, design.md, decision 10) has the exchange <see cref="Exchange.TInvest" />, its
///     tickers as the pairs, the fee of each side as both fees, its slippage and the fee of a night of a short; a run saved
///     before has the exchange Bybit.
/// </summary>
public sealed record BacktestSettings(
    IReadOnlyList<ParameterValues> Values,
    IReadOnlyList<TimeSpan> Timeframes,
    DateTimeOffset Start,
    DateTimeOffset End,
    IReadOnlyList<string>? Pairs,
    double TakerFee,
    double MakerFee)
{
    public Exchange Exchange { get; init; } = Exchange.Bybit;

    /// <summary>
    ///     The fee of a night of a short of a share; zero for Bybit.
    /// </summary>
    public double ShortNightFee { get; init; }

    /// <summary>
    ///     The slippage of a market fill of a share; that of the bench for Bybit.
    /// </summary>
    public double Slippage { get; init; } = TradeCosts.Default.Slippage;

    /// <summary>
    ///     The costs of a trade with the fees of the settings and the slippage and funding of the bench; for shares the fee of
    ///     each side, the slippage and the fee of a night of the settings, without funding.
    /// </summary>
    public TradeCosts Costs => Exchange == Exchange.TInvest
        ? new TradeCosts(TakerFee, Slippage, Funding: false, MakerFee: TakerFee, ShortNightFee: ShortNightFee)
        : TradeCosts.Default with { TakerFee = TakerFee, MakerFee = MakerFee };
}
