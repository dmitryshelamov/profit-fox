using System.Globalization;

using Microsoft.Extensions.DependencyInjection;

using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Tests.Integration.Application.Services.Candidates;
using ProfitFox.Tests.Integration.Exchange;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices;

/// <summary>
///     Change add-idea-candidate-shadow, task 3.3: the pilot in a Worker of the test process — the scanner gives a fresh idea
///     of the pilot on the live feed of the fake market-data service, its event comes with its insert, the lane of the pilot
///     decides its group and enters it virtually by the fake public book after the delay. No account, no order.
/// </summary>
public sealed partial class IdeaScanWorkerTests
{
    [Test]
    public async Task A_fresh_idea_of_the_pilot_is_decided_and_entered_virtually_by_the_Worker()
    {
        (Microsoft.Extensions.Time.Testing.FakeTimeProvider time, DateTimeOffset start) = Clock();
        Guid strategy = await Enable("close-up", "1h", stop: 0.02, target: 0.03);
        var books = new CandidateBench.FakeBooks(time);
        books.Set("BTCUSDT", 101.00m, 101.02m);
        FakeBybit bybit = new FakeBybit().Pair("BTCUSDT", 101, step: 0.01m, minQuantity: 0.01m, minNotional: 5m);
        var pilot = new Dictionary<string, string?>
        {
            ["Candidates:Enabled"] = "true",
            ["Candidates:Version"] = "worker-pilot-1",
            ["Candidates:Symbols:0"] = "BTCUSDT",
            ["Candidates:Combos:0:StrategyId"] = strategy.ToString(),
            ["Candidates:Combos:0:StrategyVersion"] = "1",
            ["Candidates:Combos:0:Timeframe"] = "5m",
            ["Candidates:Combos:0:Side"] = "long",
            ["Candidates:PollInterval"] = "00:00:00.2",
            ["Candidates:IdlePollInterval"] = "00:00:01"
        };
        WorkerHost worker = await WorkerHost.Start(
            _server,
            "w-1",
            scanner: true,
            time: time,
            runs: false,
            bybit: bybit,
            trading: new Dictionary<string, string?> { ["Trading:Enabled"] = "false" },
            settings: pilot,
            overrides: services => services.AddSingleton<IOrderBookSource>(books));
        _workers.Add(worker);
        await Warmed(time);

        DateTimeOffset close = await Idea(time, start);
        await Until(time, close.AddSeconds(30), () => Scalar<string>("SELECT state FROM candidate_attempts"), "open");

        Assert.That(await Scalar<string>("SELECT decision || ':' || reason FROM candidate_events"), Is.EqualTo("admitted:admitted"));
        Assert.That(await Scalar<DateTime>("SELECT moment FROM candidate_events"), Is.EqualTo(close.UtcDateTime));
        Assert.That(await Scalar<decimal>("SELECT entry_price FROM candidate_attempts"), Is.EqualTo(101.02m));
        Assert.That(await Scalar<string>("SELECT (stop_price, target_price, quantity)::text FROM candidate_attempts"), Is.EqualTo(string.Create(CultureInfo.InvariantCulture, $"({101 * 0.98m:0.00},{101 * 1.03m:0.00},0.98)")));
        Assert.That(await Scalar<string>("SELECT enabled::text || ' ' || version FROM candidate_lease"), Is.EqualTo("true worker-pilot-1"));
        Assert.That(bybit.Calls.Select(call => (call.Call, call.ApiKey)).Distinct(), Is.EqualTo(new[] { ("instruments-info", "") }));
        Assert.That(await Scalar<int>("SELECT (SELECT count(*) FROM trades) + (SELECT count(*) FROM trade_orders)"), Is.Zero);
    }
}
