using System.Text.Json;

using ProfitFox.Domain.Services.Backtests;
using ProfitFox.Domain.Services.Graph;
using ProfitFox.Domain.ValueObjects.Backtests;
using ProfitFox.Domain.ValueObjects.Graph;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Strategies.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Backtests;
using ProfitFox.Tests.Unit.Domain.Services.Graph;

namespace ProfitFox.Tests.Unit.Domain.Services.Backtests;

/// <summary>
///     Change add-moex-shares, task 6.1: spec strategy-backtest «Биржа прогона», «Прогон по акциям», «Граф, который на
///     акциях не считается» and «Издержки прогона по акциям» — the checks of the settings of a run of shares.
/// </summary>
public sealed class BacktestRulesShareTests
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 11, 22, 15, 30, 0, TimeSpan.Zero);
    private static readonly string[] Listed = ["BTCUSDT", "ETHUSDT"];
    private static readonly DateTimeOffset SharesStart = new DateTimeOffset(2025, 11, 22, 0, 0, 0, TimeSpan.Zero);
    private static readonly BacktestMarket On = new BacktestMarket(SharesEnabled: true, ["GAZP", "SBER"], ShareCosts.Default, SharesStart);
    private static readonly BacktestMarket Off = On with { SharesEnabled = false };
    private static readonly GraphDefinition CloseLong = Read(ShareStrategies.CloseLong);

    [Test]
    public void A_run_without_an_exchange_is_of_the_pairs_of_Bybit_as_before()
    {
        BacktestCheck check = BacktestRules.Check(new BacktestRequest(), CloseLong, StrategyKind.Idea, Listed, Now, On);

        Assert.That(check.Settings!.Exchange, Is.EqualTo(Exchange.Bybit));
        Assert.That(check.Settings.Costs, Is.EqualTo(TradeCosts.Default));
    }

    [Test]
    public void An_unknown_exchange_is_refused_on_the_exchange()
    {
        BacktestCheck check = BacktestRules.Check(new BacktestRequest(Exchange: "moex-spb"), CloseLong, StrategyKind.Idea, Listed, Now, On);

        Assert.That(check.Errors.Select(error => (error.Code, error.Field)), Is.EqualTo(new[] { (BacktestError.UnknownExchange, (string?)"exchange") }));
    }

    [Test]
    public void A_run_of_shares_while_they_are_off_is_refused()
    {
        BacktestCheck check = BacktestRules.Check(new BacktestRequest(Exchange: "tinvest"), CloseLong, StrategyKind.Idea, Listed, Now, Off);

        Assert.That(check.Errors.Select(error => error.Code), Is.EqualTo(new[] { BacktestError.SharesOff }));
        Assert.That(BacktestRules.Check(new BacktestRequest(Exchange: "tinvest"), CloseLong, StrategyKind.Idea, Listed, Now).Errors.Select(error => error.Code), Has.Member(BacktestError.SharesOff), "without what is known of the shares they are off");
    }

    [Test]
    public void A_run_of_shares_without_a_list_counts_every_share_from_the_start_of_their_history()
    {
        BacktestSettings settings = BacktestRules.Check(new BacktestRequest(Exchange: "tinvest"), CloseLong, StrategyKind.Idea, Listed, Now, On).Settings!;

        Assert.That(settings.Exchange, Is.EqualTo(Exchange.TInvest));
        Assert.That(settings.Pairs, Is.Null, "every share of the set");
        Assert.That(settings.Start, Is.EqualTo(SharesStart));
    }

    [Test]
    public void A_pair_in_a_run_of_shares_is_refused_on_its_ticker()
    {
        BacktestCheck check = BacktestRules.Check(new BacktestRequest(Pairs: ["SBER", "BTCUSDT"], Exchange: "tinvest"), CloseLong, StrategyKind.Idea, Listed, Now, On);

        Assert.That(check.Errors.Select(error => (error.Code, error.Pair)), Is.EqualTo(new[] { (BacktestError.UnknownInstrument, (string?)"BTCUSDT") }));
    }

    [Test]
    public void The_timeframe_1d_is_refused_on_shares()
    {
        BacktestCheck check = BacktestRules.Check(new BacktestRequest(Timeframes: ["1h", "1d"], Exchange: "tinvest"), CloseLong, StrategyKind.Idea, Listed, Now, On);

        Assert.That(check.Errors.Select(error => (error.Code, error.Field)), Is.EqualTo(new[] { (BacktestError.NotOnShares, (string?)"timeframes") }));
    }

    [Test]
    public void A_strategy_for_a_bot_is_refused_on_shares()
    {
        BacktestCheck check = BacktestRules.Check(new BacktestRequest(Pairs: ["SBER"], Exchange: "tinvest"), Read(Graphs.Ladder), StrategyKind.Bot, Listed, Now, On);

        Assert.That(check.Errors.Select(error => error.Code), Has.Member(BacktestError.NotOnShares));
    }

    [Test]
    public void A_graph_with_the_funding_rate_is_refused_on_its_node()
    {
        List<GraphError> errors = ShareGraphs.Check(Read(BacktestGenerator.FundingShort), ["SBER"]);

        Assert.That(errors.Select(error => (error.Code, error.Node)), Is.EqualTo(new[] { (GraphErrorCode.NotOnShares, (string?)"rate") }));
        Assert.That(errors[0].Reason, Does.Contain("фандинга нет"));
    }

    [Test]
    public void A_candle_of_BTC_on_shares_is_refused_on_its_node_and_a_candle_of_another_share_is_not()
    {
        Assert.That(ShareGraphs.Check(Read(ShareStrategies.WithPairCandle("BTCUSDT")), ["GAZP", "SBER"]).Select(error => error.Node), Is.EqualTo(new[] { "other" }));
        Assert.That(ShareGraphs.Check(Read(ShareStrategies.WithPairCandle("SBER")), ["GAZP", "SBER"]), Is.Empty);
    }

    [Test]
    public void A_run_of_shares_without_rates_has_the_fee_of_0_05_and_the_night_of_0_07_percent_in_its_settings()
    {
        BacktestSettings settings = BacktestRules.Check(new BacktestRequest(Exchange: "tinvest"), CloseLong, StrategyKind.Idea, Listed, Now, On).Settings!;

        Assert.That((settings.TakerFee, settings.MakerFee, settings.ShortNightFee, settings.Slippage), Is.EqualTo((0.0005, 0.0005, 0.0007, 0.0005)));
        Assert.That(settings.Costs, Is.EqualTo(new TradeCosts(0.0005, 0.0005, Funding: false, MakerFee: 0.0005, ShortNightFee: 0.0007)));
    }

    [Test]
    public void A_run_of_shares_with_its_own_fee_of_a_night_pays_it()
    {
        BacktestSettings settings = BacktestRules.Check(new BacktestRequest(Exchange: "tinvest", ShortNightFee: 0.001), CloseLong, StrategyKind.Idea, Listed, Now, On).Settings!;

        Assert.That(settings.Costs.ShortNightFee, Is.EqualTo(0.001));
    }

    private static GraphDefinition Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        return StrategyGraph.ReadForm(document.RootElement).Value!;
    }
}
