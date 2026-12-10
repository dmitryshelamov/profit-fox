using System.Diagnostics;
using System.Net;

using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Tests.Integration.MarketData;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Review of group 11 of change redesign-pair-page: on the stand a request of the tab «Спот и монета» lasted 4–6 minutes
///     while the market-data service reset its connections. Whatever the service does — holds a request without an answer,
///     breaks the connection, or answers in 30 seconds, from the start or once the catalog was read —, every request of the
///     page of a pair answers within 15 seconds of real time: partly, «loading» or 502 (spec pair-page-layout «Сбой одного
///     источника»). The clock is the real one: the limits of the reads are of real time.
/// </summary>
[NonParallelizable]
public sealed class MarketDataOutageApiTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private MarketDataServer _market = null!;

    [SetUp]
    public async Task Start()
    {
        await BenchDatabase.Reset();
        _market = await MarketDataServer.Start(sockets: true);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await BenchServices.Get<IMarketPairRepository>().ReplaceAsync(
            [new MarketPair("BTCUSDT", 100.25m, 0.0062m, 0.0185m, 0.0437m, 3_100_000_000m, 4_784_000m, 4_784_000m * 100.25m, 0.000184m, null, now)],
            CancellationToken.None);
    }

    [TearDown]
    public async Task Stop()
    {
        _market.Data.Outage = FakeOutage.None;
        await _market.DisposeAsync();
    }

    [TestCase(FakeOutage.Hang, true)]
    [TestCase(FakeOutage.Reset, true)]
    [TestCase(FakeOutage.Slow, true)]
    [TestCase(FakeOutage.Hang, false)]
    [TestCase(FakeOutage.Reset, false)]
    [TestCase(FakeOutage.Slow, false)]
    public async Task The_spot_answers_within_15_seconds_whatever_the_service_does(FakeOutage outage, bool afterCatalog)
    {
        await using var api = new BenchTestApplication(_market);
        if (afterCatalog)
        {
            Assert.That((await api.Http.GetAsync("/api/market/pairs/BTCUSDT")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        _market.Data.OutageAfterCatalog = afterCatalog;
        _market.Data.Outage = outage;
        (HttpStatusCode status, TimeSpan took) = await Timed(api, "/api/market/pairs/BTCUSDT/spot");

        Assert.That(took, Is.LessThan(Limit), $"{status} in {took.TotalSeconds:F1} s");
        Assert.That(status, Is.AnyOf(HttpStatusCode.OK, HttpStatusCode.BadGateway));
    }

    // The requests of the page of a pair: the chart and its panels, the column and the tabs.
    private static readonly string[] Routes =
    [
        "spot", "liquidations", "chart/liquidations?timeframe=1h", "funding", "funding/payments?page=1", "chart/funding-rate?timeframe=1h",
        "long-short", "chart/long-short?timeframe=1h", "indicators", "chart?timeframe=1h", "chart/open-interest?timeframe=1h"
    ];

    // Every request of the page at once, as the page asks them.
    [TestCase(FakeOutage.Hang, true)]
    [TestCase(FakeOutage.Reset, true)]
    [TestCase(FakeOutage.Slow, true)]
    [TestCase(FakeOutage.Hang, false)]
    [TestCase(FakeOutage.Reset, false)]
    [TestCase(FakeOutage.Slow, false)]
    public async Task Every_request_of_the_page_answers_within_15_seconds_whatever_the_service_does(FakeOutage outage, bool afterCatalog)
    {
        await using var api = new BenchTestApplication(_market);
        if (afterCatalog)
        {
            Assert.That((await api.Http.GetAsync("/api/market/pairs/BTCUSDT")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        _market.Data.OutageAfterCatalog = afterCatalog;
        _market.Data.Outage = outage;
        (HttpStatusCode Status, TimeSpan Took)[] answers = await Task.WhenAll(Routes.Select(route => Timed(api, $"/api/market/pairs/BTCUSDT/{route}")));

        string told = string.Join("; ", Routes.Zip(answers, (route, answer) => $"{route}: {answer.Status} in {answer.Took.TotalSeconds:F1} s"));
        Assert.That(answers.Select(answer => answer.Took), Is.All.LessThan(Limit), told);
        Assert.That(answers.Select(answer => answer.Status), Is.All.AnyOf(HttpStatusCode.OK, HttpStatusCode.BadGateway), told);
    }

    // A service that answers every request just inside the limit of a step, 9 seconds: no step runs out of time, and a request
    // whose steps go one after another — the list of pairs, the catalog of coins, the candles — adds them up.
    [Test]
    public async Task Every_request_of_the_page_answers_within_15_seconds_when_every_answer_takes_9_seconds()
    {
        await using var api = new BenchTestApplication(_market);
        _market.Data.SlowAnswer = TimeSpan.FromSeconds(9);
        _market.Data.Outage = FakeOutage.Slow;

        (HttpStatusCode Status, TimeSpan Took)[] answers = await Task.WhenAll(Routes.Select(route => Timed(api, $"/api/market/pairs/BTCUSDT/{route}")));

        string told = string.Join("; ", Routes.Zip(answers, (route, answer) => $"{route}: {answer.Status} in {answer.Took.TotalSeconds:F1} s"));
        Assert.That(answers.Select(answer => answer.Took), Is.All.LessThan(Limit), told);
        Assert.That(answers.Select(answer => answer.Status), Is.All.AnyOf(HttpStatusCode.OK, HttpStatusCode.BadGateway), told);
    }

    // Nine pairs, each with a spot pair, asked at once once the catalog was read.
    [TestCase(FakeOutage.Hang)]
    [TestCase(FakeOutage.Reset)]
    [TestCase(FakeOutage.Slow)]
    public async Task Nine_pairs_at_once_answer_within_15_seconds(FakeOutage outage)
    {
        string[] symbols = [.. Enumerable.Range(1, 9).Select(number => $"P{number}USDT")];
        _market.Data.Catalog = "[" + string.Join(",", symbols.SelectMany(Listings)) + "]";
        await using var api = new BenchTestApplication(_market);
        Assert.That((await api.Http.GetAsync($"/api/market/pairs/{symbols[0]}")).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        _market.Data.OutageAfterCatalog = true;
        _market.Data.Outage = outage;
        (HttpStatusCode Status, TimeSpan Took)[] answers = await Task.WhenAll(symbols.Select(symbol => Timed(api, $"/api/market/pairs/{symbol}/spot")));

        string told = string.Join("; ", symbols.Zip(answers, (symbol, answer) => $"{symbol}: {answer.Status} in {answer.Took.TotalSeconds:F1} s"));
        Assert.That(answers.Select(answer => answer.Took), Is.All.LessThan(Limit), told);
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
