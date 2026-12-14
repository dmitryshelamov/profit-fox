using System.Diagnostics;
using System.Net;

using Microsoft.Extensions.Logging;

using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Tests.Integration.MarketData;
using ProfitFox.Tests.Shared.Logging;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Review of group 11 of change redesign-pair-page: on the stand a request of the tab «Спот и монета» lasted 4–6 minutes
///     while the market-data service reset its connections. Whatever the service does — holds a request without an answer,
///     breaks the connection, or answers each request just inside the limit of a read —, every request of the page of a pair
///     answers within 15 seconds of real time: partly, «loading» or 502 (spec pair-page-layout «Общий срок запроса страницы
///     пары»). The service runs on real sockets, as the bench reaches it; the clock is the real one. The host of the API is
///     built before the watch starts (closing review of group 11).
/// </summary>
[NonParallelizable]
public sealed class MarketDataOutageApiTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    // The requests of the page of a pair that read the market-data service: the chart and its panels, the column and the tabs.
    private static readonly string[] Routes =
    [
        "spot", "liquidations", "chart/liquidations?timeframe=1h", "funding", "funding/payments?page=1", "chart/funding-rate?timeframe=1h",
        "long-short", "chart/long-short?timeframe=1h", "indicators", "chart?timeframe=1h", "chart/open-interest?timeframe=1h"
    ];

    private MarketDataServer _market = null!;

    [SetUp]
    public async Task Start()
    {
        await BenchDatabase.Reset();
        _market = await MarketDataServer.Start(sockets: true);
        await BenchServices.Get<IMarketPairRepository>().ReplaceAsync(
            [new MarketPair("BTCUSDT", 100.25m, 0.0062m, 0.0185m, 0.0437m, 3_100_000_000m, 4_784_000m, 4_784_000m * 100.25m, 0.000184m, null, DateTimeOffset.UtcNow)],
            CancellationToken.None);
    }

    [TearDown]
    public async Task Stop()
    {
        _market.Data.Outage = FakeOutage.None;
        await _market.DisposeAsync();
    }

    // Scenario «Шаги одного запроса складываются»: a service that answers each request in 9 seconds, just inside the limit of
    // a read — the steps of one request, one after another, added up to 27–36 seconds before the deadline. The journal tells
    // the request past its deadline with the state of the thread pool and the oldest read under way.
    [Test]
    public async Task Every_request_of_the_page_answers_within_15_seconds_when_every_answer_takes_9_seconds()
    {
        var log = new ListLogger();
        await using BenchTestApplication api = await Warm(new BenchTestApplication(_market, log: log));
        _market.Data.SlowAnswer = TimeSpan.FromSeconds(9);
        _market.Data.Outage = FakeOutage.Slow;

        (HttpStatusCode Status, TimeSpan Took)[] answers = await Task.WhenAll(Routes.Select(route => Timed(api, $"/api/market/pairs/BTCUSDT/{route}")));

        string told = string.Join("; ", Routes.Zip(answers, (route, answer) => $"{route}: {answer.Status} in {answer.Took.TotalSeconds:F1} s"));
        Assert.That(answers.Select(answer => answer.Took), Is.All.LessThan(Limit), told);
        Assert.That(answers.Select(answer => answer.Status), Is.All.AnyOf(HttpStatusCode.OK, HttpStatusCode.BadGateway), told);
        string late = Entries(log).First(entry => entry.Contains("did not end in 14 s", StringComparison.Ordinal));
        Assert.That(late, Does.Contain("the thread pool has").And.Contain("the oldest read under way is"));
    }

    // Scenario «Сервис молчит»: from the start the service accepts the connections and does not answer.
    [Test]
    public async Task The_spot_answers_within_15_seconds_while_the_service_is_silent_from_the_start()
    {
        await using BenchTestApplication api = await Warm(new BenchTestApplication(_market));
        _market.Data.Outage = FakeOutage.Hang;

        (HttpStatusCode status, TimeSpan took) = await Timed(api, "/api/market/pairs/BTCUSDT/spot");

        Assert.That(took, Is.LessThan(Limit), $"{status} in {took.TotalSeconds:F1} s");
        Assert.That(status, Is.EqualTo(HttpStatusCode.BadGateway));
    }

    // The service breaks its connections once the catalog was read: the spot answers what it has.
    [Test]
    public async Task The_spot_answers_within_15_seconds_while_the_service_breaks_its_connections_after_the_catalog()
    {
        await using BenchTestApplication api = await Warm(new BenchTestApplication(_market));
        Assert.That((await api.Http.GetAsync("/api/market/pairs/BTCUSDT")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        _market.Data.OutageAfterCatalog = true;
        _market.Data.Outage = FakeOutage.Reset;

        (HttpStatusCode status, TimeSpan took) = await Timed(api, "/api/market/pairs/BTCUSDT/spot");

        Assert.That(took, Is.LessThan(Limit), $"{status} in {took.TotalSeconds:F1} s");
        Assert.That(status, Is.AnyOf(HttpStatusCode.OK, HttpStatusCode.BadGateway));
    }

    // Scenario «Девять пар разом»: nine pairs, each with a spot pair, asked at once while the service holds the requests.
    [Test]
    public async Task Nine_pairs_at_once_answer_within_15_seconds()
    {
        string[] symbols = [.. Enumerable.Range(1, 9).Select(number => $"P{number}USDT")];
        _market.Data.Catalog = "[" + string.Join(",", symbols.SelectMany(Listings)) + "]";
        await using BenchTestApplication api = await Warm(new BenchTestApplication(_market));
        Assert.That((await api.Http.GetAsync($"/api/market/pairs/{symbols[0]}")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        _market.Data.OutageAfterCatalog = true;
        _market.Data.Outage = FakeOutage.Hang;

        (HttpStatusCode Status, TimeSpan Took)[] answers = await Task.WhenAll(symbols.Select(symbol => Timed(api, $"/api/market/pairs/{symbol}/spot")));

        string told = string.Join("; ", symbols.Zip(answers, (symbol, answer) => $"{symbol}: {answer.Status} in {answer.Took.TotalSeconds:F1} s"));
        Assert.That(answers.Select(answer => answer.Took), Is.All.LessThan(Limit), told);
    }

    // Closing review of group 11: a read that fails after its request was answered 502 at the deadline is written to the
    // journal by the rule of a failed read, and touches nothing of the request. The second window of 30 days of the payments
    // of page 2 fails at 18 seconds.
    [Test]
    public async Task A_read_that_fails_after_the_deadline_is_written_to_the_journal()
    {
        var log = new ListLogger();
        await using BenchTestApplication api = await Warm(new BenchTestApplication(_market, log: log));
        Assert.That((await api.Http.GetAsync("/api/market/pairs/BTCUSDT")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        int payments = 0;
        _market.Data.FailWhen = path => path.Contains("funding-payments", StringComparison.Ordinal) && Interlocked.Increment(ref payments) > 1;
        _market.Data.SlowAnswer = TimeSpan.FromSeconds(9);
        _market.Data.OutageAfterCatalog = true;
        _market.Data.Outage = FakeOutage.Slow;

        (HttpStatusCode status, TimeSpan took) = await Timed(api, "/api/market/pairs/BTCUSDT/funding/payments?page=2");
        var written = Stopwatch.StartNew();
        while (!Entries(log).Any(entry => entry.Contains("market-data service failed on api/market/pairs/{symbol}/funding/payments", StringComparison.OrdinalIgnoreCase)) && written.Elapsed < TimeSpan.FromSeconds(20))
        {
            await Task.Delay(100);
        }

        Assert.That((status, took < Limit), Is.EqualTo((HttpStatusCode.BadGateway, true)), $"{status} in {took.TotalSeconds:F1} s");
        Assert.That(Entries(log), Has.Some.Contains("market-data service failed on api/market/pairs/{symbol}/funding/payments").IgnoreCase);
    }

    // The host of the API built and its first request answered before the watch starts.
    private static async Task<BenchTestApplication> Warm(BenchTestApplication api)
    {
        Assert.That((await api.Http.GetAsync("/api/market/pairs")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return api;
    }

    private static List<string> Entries(ListLogger log)
    {
        lock (log.Entries)
        {
            return [.. log.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message)];
        }
    }

    // The perpetual and the spot pair of a symbol in the catalog of the service.
    private static string[] Listings(string symbol)
    {
        string coin = symbol[..^4];
        return
        [
            $$"""{ "id": "{{symbol}}", "listing": { "category": "Linear", "symbol": "{{symbol}}", "baseAsset": "{{coin}}", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null }""",
            $$"""{ "id": "spot-{{symbol}}", "listing": { "category": "Spot", "symbol": "{{symbol}}", "baseAsset": "{{coin}}", "quoteAsset": "USDT", "status": "Trading", "contractType": null }, "delistedAt": null }"""
        ];
    }

    private static async Task<(HttpStatusCode Status, TimeSpan Took)> Timed(BenchTestApplication api, string path)
    {
        var watch = Stopwatch.StartNew();
        using var cut = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            HttpResponseMessage response = await api.Http.GetAsync(path, cut.Token);
            return (response.StatusCode, watch.Elapsed);
        }
        catch (OperationCanceledException)
        {
            return (HttpStatusCode.RequestTimeout, watch.Elapsed);
        }
    }
}
