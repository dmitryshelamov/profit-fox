using System.Diagnostics;
using System.Globalization;

using ProfitFox.Application.Services.Candidates;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Ideas;

using static ProfitFox.Tests.Integration.Application.Services.Candidates.CandidateBench;

namespace ProfitFox.Tests.Integration.Application.Services.Candidates;

/// <summary>
///     Change add-idea-candidate-shadow, task 4.4: one stream of ideas written by the path of the scanner with the pilot off
///     and with a small pilot, on the fake market: the size of the run, its time, the events and the public requests and
///     subscriptions. The
///     pilot off writes the ideas as before with no event and no request; the small pilot writes an event an idea of its pairs
///     and combinations only and keeps to its limits. The numbers go to the output of the test.
/// </summary>
[NonParallelizable]
public sealed class CandidateStreamTests
{
    private const int Moments = 20;
    private static readonly string[] Symbols = [.. Enumerable.Range(0, 18).Select(index => $"P{index:00}USDT").Prepend("ETHUSDT").Prepend("BTCUSDT")];

    [SetUp]
    public async Task Empty()
    {
        await BenchDatabase.Reset();
    }

    [Test]
    public async Task The_same_stream_with_the_pilot_off_and_with_a_small_pilot()
    {
        (int ideas, TimeSpan time, int events, int requests) off = await Run(enabled: false);
        await BenchDatabase.Reset();
        (int ideas, TimeSpan time, int events, int requests) on = await Run(enabled: true);

        TestContext.Out.WriteLine(string.Create(CultureInfo.InvariantCulture, $"pilot off: {off.ideas} ideas, {off.time.TotalMilliseconds:0} ms, {off.events} events, {off.requests} public requests and subscriptions"));
        int groups = await Count("candidate_groups");
        int attempts = await Count("candidate_attempts");
        TestContext.Out.WriteLine(string.Create(CultureInfo.InvariantCulture, $"small pilot: {on.ideas} ideas, {on.time.TotalMilliseconds:0} ms, {on.events} events, {on.requests} public requests and subscriptions, {groups} groups, {attempts} attempts"));
        Assert.That((off.ideas, off.events, off.requests), Is.EqualTo((Moments * Symbols.Length * 2, 0, 0)));
        Assert.That((on.ideas, on.events), Is.EqualTo((Moments * Symbols.Length * 2, Moments * 2 * 2)), "the two pairs and two combinations of the pilot");
        Assert.That(groups, Is.EqualTo(Moments * 2));
        Assert.That(attempts, Is.LessThanOrEqualTo(5), "the limit of the day");
        Assert.That(on.requests, Is.LessThanOrEqualTo(Moments * 2 + 10), "a subscription a pair and a stretch of work, the rules once a pair");
    }

    private static async Task<(int Ideas, TimeSpan Time, int Events, int Requests)> Run(bool enabled)
    {
        var bench = new CandidateBench(settings => settings.Enabled = enabled);
        bench.Live.Set("BTCUSDT", 100.00m, 100.02m);
        bench.Live.Set("ETHUSDT", 100.00m, 100.02m);
        var pilot = new CandidatePilot(bench.Settings);
        await pilot.RegisterAsync(bench.Candidates, null, CancellationToken.None);
        CandidateProcessor worker = bench.Worker();
        var watch = Stopwatch.StartNew();
        for (int moment = 0; moment < Moments; moment++)
        {
            DateTimeOffset close = Noon.AddMinutes(5 * moment);
            bench.Time.SetUtcNow(close.AddSeconds(5));
            foreach (string symbol in Symbols)
            {
                foreach ((Guid strategy, int version) in new[] { (Strategy, 4), (Other, 1) })
                {
                    Idea idea = IdeaGenerator.Generate(strategy: strategy, version: version, symbol: symbol, side: ProfitFox.Domain.ValueObjects.Graph.Enums.EntrySide.Long, moment: close, stop: 0.02, target: 0.03, close: 100m);
                    CandidateIntake? intake = pilot.Intake(idea, live: true, bench.Time.GetUtcNow());
                    await bench.Ideas.AddAsync(idea, CancellationToken.None, intake);
                }
            }

            await bench.At(close.AddSeconds(8), worker);
            await bench.At(close.AddSeconds(11), worker);
        }

        watch.Stop();
        Assert.That(bench.Live.Opened.Select(opened => opened.Symbol).Distinct(), Is.SubsetOf(new[] { "BTCUSDT", "ETHUSDT" }), "only the pairs of the pilot are followed");
        return (await Count("ideas"), watch.Elapsed, await Count("candidate_events"), bench.Bybit.Calls.Count + bench.Live.Opened.Count);
    }
}
