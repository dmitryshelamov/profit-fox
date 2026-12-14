using System.Text.Json;

using Dapper;

using MediatR;

using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using ProfitFox.Application.Commands.Backtests.ExecuteBacktest;
using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.Entities.Backtests;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Backtests;
using ProfitFox.Domain.Services.Graph;
using ProfitFox.Domain.ValueObjects.Backtests;
using ProfitFox.Domain.ValueObjects.Graph;
using ProfitFox.Domain.ValueObjects.Runs;
using ProfitFox.Tests.Integration.MarketData;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Backtests;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Application.Commands.Backtests;

/// <summary>
///     Change add-moex-shares, task 6.2: a run of shares from the start to the end on the fake history and the fake schedule
///     — every share of the set, its candles of the main session only, no funding, random entries within the exchange,
///     amounts in roubles; two equal runs give one result and one hash, and a changed end of trading of one day changes the
///     hash.
/// </summary>
[NonParallelizable]
public sealed class ExecuteShareBacktestTests
{
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);
    private static readonly DateTimeOffset Start = new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = new DateTimeOffset(2026, 1, 19, 0, 0, 0, TimeSpan.Zero);
    private static readonly TInvestSettings Shares = new TInvestSettings(Enabled: true, HistoryStart: Start);
    private MarketDataServer _server = null!;

    [SetUp]
    public async Task Begin()
    {
        FakeMarketData.CoveredUntil = null;
        await BenchDatabase.Reset();
        _server = await MarketDataServer.Start();
        _server.Data.Schedule.AddRange(Weekdays(new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1)).Select(day => new FakeScheduleDay(day)));
        // The close of a share rises above 100 every other hour, so the first-time of the strategy comes again and again.
        _server.Data.CloseAt = (instrument, open) => instrument is "sber" or "gazp" ? (open.Hour % 2 == 0 ? "100.5" : "99.5") : null;
    }

    [TearDown]
    public async Task Stop()
    {
        await _server.DisposeAsync();
    }

    [Test]
    public async Task A_run_of_shares_counts_every_share_on_the_candles_of_its_sessions_without_funding()
    {
        BacktestOutcome outcome = await Run(Generate());

        Assert.That(outcome.Pairs, Is.EqualTo(2), "GAZP and SBER");
        SetSummary numbers = outcome.Sets.Single().Numbers;
        Assert.That(numbers.Trades, Is.GreaterThan(0), JsonSerializer.Serialize(numbers));
        Assert.That(_server.Data.FundingRequests, Is.Empty, "a share has no funding");
        Assert.That(_server.Data.InterestRequests, Is.Empty);
        Assert.That(_server.Data.CandleRequests.Select(request => request.InstrumentIds.Single()).Distinct().Order(), Is.EqualTo(new[] { "gazp", "sber" }));
        Assert.That(_server.Data.CandleRequests.Select(request => request.To.ToDateTimeOffset()), Has.All.LessThanOrEqualTo(End));
    }

    [Test]
    public async Task Two_equal_runs_of_shares_give_one_result_and_one_hash()
    {
        BacktestOutcome first = await Run(Generate());
        BacktestOutcome second = await Run(Generate());

        Assert.That(second.DataHash, Is.EqualTo(first.DataHash));
        Assert.That(JsonSerializer.Serialize(second.Sets.Select(set => set.Numbers)), Is.EqualTo(JsonSerializer.Serialize(first.Sets.Select(set => set.Numbers))));
    }

    [Test]
    public async Task A_changed_end_of_trading_of_one_day_changes_the_hash()
    {
        BacktestOutcome before = await Run(Generate());
        int index = _server.Data.Schedule.FindIndex(day => day.Day.Date == new DateOnly(2026, 1, 8));
        _server.Data.Schedule[index] = new FakeScheduleDay(Session(new DateOnly(2026, 1, 8), "10:00", "18:40", "18:50"));

        BacktestOutcome after = await Run(Generate());

        Assert.That(after.DataHash, Is.Not.EqualTo(before.DataHash));
    }

    [Test]
    public async Task The_settings_of_a_run_of_shares_are_kept_with_the_exchange_and_those_saved_before_read_as_Bybit()
    {
        await using ServiceProvider services = BenchServices.Start(_server, shares: Shares);
        IBacktestRepository backtests = services.GetRequiredService<IBacktestRepository>();
        Backtest shares = Generate();
        Backtest pairs = BacktestGenerator.Generate();
        await backtests.EnqueueAsync(shares, CancellationToken.None);
        await backtests.EnqueueAsync(pairs, CancellationToken.None);

        BacktestSettings read = (await backtests.FindAsync(shares.Id, CancellationToken.None))!.Settings;
        BacktestSettings old = (await backtests.FindAsync(pairs.Id, CancellationToken.None))!.Settings;

        Assert.That((read.Exchange, read.ShortNightFee), Is.EqualTo((MarketExchange.TInvest, 0.0007)));
        Assert.That(old.Exchange, Is.EqualTo(MarketExchange.Bybit));
        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        string stored = await connection.ExecuteScalarAsync<string>("SELECT settings::text FROM backtests WHERE id = @Id", new { pairs.Id }) ?? "";
        Assert.That(stored, Does.Not.Contain("exchange"), "the settings of a run of pairs are written as they were");
    }

    private static Backtest Generate()
    {
        Backtest template = BacktestGenerator.Generate();
        using var document = JsonDocument.Parse(ShareStrategies.CloseLong);
        GraphDefinition graph = StrategyGraph.ReadForm(document.RootElement).Value!;
        var settings = new BacktestSettings([], [TimeSpan.FromHours(1)], Start, End, Pairs: null, 0.0005, 0.0005)
        {
            Exchange = MarketExchange.TInvest,
            ShortNightFee = 0.0007,
            Slippage = 0.0005
        };
        IReadOnlyList<BacktestSet> sets = BacktestGrid.Of(settings);
        return new Backtest
        {
            Id = Guid.NewGuid().ToString("N"),
            StrategyId = template.StrategyId,
            StrategyName = "close-long",
            StrategyVersion = 1,
            Kind = template.Kind,
            Graph = graph,
            Settings = settings,
            Sets = [.. sets.Select(set => new BacktestSetOutcome(set, Numbers: null))],
            SetCount = sets.Count
        };
    }

    private async Task<BacktestOutcome> Run(Backtest backtest)
    {
        // A new process each time: the calendar is read at the start of a run.
        await using ServiceProvider services = BenchServices.Start(_server, shares: Shares);
        IBacktestRepository backtests = services.GetRequiredService<IBacktestRepository>();
        await backtests.EnqueueAsync(backtest, CancellationToken.None);
        Backtest claimed = (await backtests.ClaimAsync("w-1", Lease, CancellationToken.None))!;
        ExecuteBacktestResult result = await services.GetRequiredService<ISender>().Send(new ExecuteBacktestCommand(claimed, new RunAssignment(claimed.Id, "w-1")));
        Assert.That((await backtests.FindAsync(claimed.Id, CancellationToken.None))!.Status, Is.EqualTo(BacktestState.Done));
        return result.Outcome;
    }
}
