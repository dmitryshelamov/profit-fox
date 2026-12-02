using System.Globalization;

using Microsoft.Extensions.Time.Testing;

using ProfitFox.Tests.Integration.Exchange;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices;

/// <summary>
///     Change add-idea-candidate-shadow, task 3.3, and change use-live-book-in-candidate-pilot, task 6.1: the pilot in a Worker
///     of the test process on a fake public socket of Bybit, no account — the scanner gives a fresh idea of the pilot on the
///     live feed of the fake market-data service, its event comes with its insert, the lane of the pilot subscribes to the
///     book and the trades of the pair, decides the group and enters it virtually by the live book after the delay; the
///     Worker restarts in the middle of the position and the next one checks the downtime by the closed minutes; a trade at
///     the target exits it by the book right after it, and the result is written. No REST book, no key, no order.
/// </summary>
public sealed partial class IdeaScanWorkerTests
{
    [Test]
    public async Task A_fresh_idea_of_the_pilot_goes_to_a_virtual_result_by_the_socket_across_a_restart_of_the_Worker()
    {
        (FakeTimeProvider time, DateTimeOffset start) = Clock();
        Guid strategy = await Enable("close-up", "1h", stop: 0.02, target: 0.03);
        await using FakeBybitSocket socket = await FakeBybitSocket.Start();
        socket.OnSubscribe = topic => topic == "orderbook.50.BTCUSDT"
            ? FakeBybitSocket.Snapshot("BTCUSDT", 1, time.GetUtcNow(), [(101.00m, 10), (100.99m, 10)], [(101.02m, 10), (101.03m, 10)])
            : null;
        FakeBybit bybit = new FakeBybit().Pair("BTCUSDT", 101, step: 0.01m, minQuantity: 0.01m, minNotional: 5m);
        var pilot = new Dictionary<string, string?>
        {
            ["Bybit:SocketAddress"] = socket.Address,
            ["Candidates:Enabled"] = "true",
            ["Candidates:Version"] = "worker-pilot-1",
            ["Candidates:Symbols:0"] = "*",
            ["Candidates:Combos:0:StrategyId"] = strategy.ToString(),
            ["Candidates:Combos:0:StrategyVersion"] = "*",
            ["Candidates:Combos:0:Timeframe"] = "5m",
            ["Candidates:Combos:0:Side"] = "*",
            ["Candidates:PollInterval"] = "00:00:00.2",
            ["Candidates:IdlePollInterval"] = "00:00:01"
        };
        WorkerHost first = await WorkerHost.Start(_server, "w-1", scanner: true, time: time, runs: false, bybit: bybit, trading: new Dictionary<string, string?> { ["Trading:Enabled"] = "false" }, settings: pilot);
        _workers.Add(first);
        await Warmed(time);

        DateTimeOffset close = await Idea(time, start);
        await Until(time, close.AddSeconds(30), () => Scalar<string>("SELECT state FROM candidate_attempts"), "open");

        Assert.That(await Scalar<string>("SELECT decision || ':' || reason FROM candidate_events"), Is.EqualTo("admitted:admitted"));
        Assert.That(await Scalar<DateTime>("SELECT moment FROM candidate_events"), Is.EqualTo(close.UtcDateTime));
        Assert.That(await Scalar<decimal>("SELECT entry_price FROM candidate_attempts"), Is.EqualTo(101.02m));
        Assert.That(await Scalar<string>("SELECT (stop_price, target_price, quantity)::text FROM candidate_attempts"), Is.EqualTo(string.Create(CultureInfo.InvariantCulture, $"({101 * 0.98m:0.00},{101 * 1.03m:0.00},0.98)")));
        Assert.That(await Scalar<string>("SELECT entry_book -> 'asks' -> 0 ->> 0 FROM candidate_attempts"), Is.EqualTo("101.02"), "the book of the entry");
        Assert.That(await Scalar<string>("SELECT enabled::text || ' ' || version FROM candidate_lease"), Is.EqualTo("true worker-pilot-1"));

        // The Worker restarts in the middle of the position; the next one takes the lease, subscribes again and checks the
        // downtime by the closed minutes of the market-data service, which touch no level (100–101).
        await first.DisposeAsync();
        _workers.Remove(first);
        DateTimeOffset restart = time.GetUtcNow();
        WorkerHost second = await WorkerHost.Start(_server, "w-2", time: time, runs: false, bybit: bybit, trading: new Dictionary<string, string?> { ["Trading:Enabled"] = "false" }, settings: pilot);
        _workers.Add(second);
        await Until(time, restart.AddMinutes(2));
        await Poll.Until("the downtime is checked and the trades are watched again", async () =>
        {
            time.Advance(TimeSpan.FromMilliseconds(200));
            return await Scalar<DateTime?>("SELECT watched_until FROM candidate_attempts WHERE state = 'open'") is { } watched && watched > restart.AddMinutes(2).UtcDateTime;
        });

        await socket.Send(FakeBybitSocket.Snapshot("BTCUSDT", 100, time.GetUtcNow(), [(104.40m, 10), (104.39m, 10)], [(104.42m, 10), (104.43m, 10)]));
        await Task.Delay(500);
        DateTimeOffset traded = time.GetUtcNow();
        await socket.Send(FakeBybitSocket.Trade("BTCUSDT", 104.10m, 0.01m, traded, "target-1"));
        await Until(time, traded.AddSeconds(5), () => Scalar<string>("SELECT state || ':' || reason FROM candidate_attempts"), "closed:closed");

        Assert.That(await Scalar<string>("SELECT exit_reason || ' ' || (trigger_price = 104.10)::text || ' ' || (exit_price = 104.40)::text FROM candidate_attempts"), Is.EqualTo("target true true"), "the trade at the target, the bids right after it");
        Assert.That(await Scalar<DateTime>("SELECT trigger_at FROM candidate_attempts"), Is.EqualTo(new DateTimeOffset(traded.UtcTicks - traded.UtcTicks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero).UtcDateTime));
        Assert.That(await Scalar<decimal?>("SELECT net FROM candidate_attempts"), Is.Not.Null);
        Assert.That(await Scalar<bool>("SELECT NOT ambiguous AND exit_book IS NOT NULL AND decision_book IS NOT NULL FROM candidate_attempts"), Is.True);
        Assert.That(bybit.Calls.Select(call => (call.Call, call.ApiKey)).Distinct(), Is.EqualTo(new[] { ("instruments-info", "") }), "only the public rules of the pair by REST");
        Assert.That(socket.Received, Has.None.Contains("\"auth\"").And.None.Contains("\"order\"").And.None.Contains("execution").And.None.Contains("position"), "only public topics");
        Assert.That(await Scalar<int>("SELECT (SELECT count(*) FROM trades) + (SELECT count(*) FROM trade_orders) + (SELECT count(*) FROM exchange_accounts)"), Is.Zero);
    }
}
