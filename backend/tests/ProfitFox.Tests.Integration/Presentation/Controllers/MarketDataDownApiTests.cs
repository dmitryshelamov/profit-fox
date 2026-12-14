using System.Net;
using System.Text.Json;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Tests.Shared.Logging;
using ProfitFox.Tests.Integration.MarketData;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change redesign-pair-page, defect 3 of the stand (task 10.4): the market-data service stops answering while the page of
///     a pair is open. The list of pairs read last stays, so the header comes from the snapshot of the base; a process that has
///     never read the catalog refuses with 502; the page reads «Сервис данных не отвечает», not the text of the exception.
/// </summary>
[NonParallelizable]
public sealed class MarketDataDownApiTests
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 11, 30, 9, 2, 0, TimeSpan.Zero);
    private MarketDataServer _market = null!;

    [SetUp]
    public async Task Start()
    {
        await BenchDatabase.Reset();
        _market = await MarketDataServer.Start();
        _market.Data.Time = new FakeTimeProvider(Now);
        await BenchServices.Get<IMarketPairRepository>().ReplaceAsync(
            [new MarketPair("SOLUSDT", 238.42m, 0.0062m, 0.0185m, 0.0437m, 3_100_000_000m, 4_784_000m, 4_784_000m * 238.42m, 0.000184m, null, Now)],
            CancellationToken.None);
    }

    [TearDown]
    public async Task Stop()
    {
        await _market.DisposeAsync();
    }

    // Defect 3a: the service stopped after the page was read; an hour later the header is still that of the snapshot.
    [Test]
    public async Task The_pair_keeps_its_snapshot_when_the_catalog_stops_answering()
    {
        var clock = new FakeTimeProvider(Now);
        await using var api = new BenchTestApplication(_market, time: clock);
        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT")).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        _market.Data.Catalog = "not json";
        clock.Advance(TimeSpan.FromHours(1));
        HttpResponseMessage response = await api.Http.GetAsync("/api/market/pairs/SOLUSDT");
        string body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        using var answer = JsonDocument.Parse(body);
        Assert.That(answer.RootElement.GetProperty("price").GetDouble(), Is.EqualTo(238.42));
    }

    // Review of the stand: a pair listed after the list read last, while the service does not answer, is not «Пары нет» —
    // the service does not answer (502).
    [Test]
    public async Task A_symbol_the_list_read_last_does_not_have_is_502_while_the_catalog_does_not_answer()
    {
        var clock = new FakeTimeProvider(Now);
        await using var api = new BenchTestApplication(_market, time: clock);
        Assert.That((await api.Http.GetAsync("/api/market/pairs/NOSUCHUSDT")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "404 while the catalog answers");

        _market.Data.Catalog = "not json";
        clock.Advance(TimeSpan.FromHours(1));
        HttpResponseMessage response = await api.Http.GetAsync("/api/market/pairs/NEWUSDT");
        using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Assert.That(answer.RootElement.GetProperty("detail").GetString(), Is.EqualTo("Сервис данных не отвечает"));
    }

    // Review of the stand: the journal tells a failed read of a route once a minute with its stack, not on every request.
    [Test]
    public async Task A_failed_read_is_written_to_the_journal_once_a_minute_for_each_route()
    {
        var clock = new FakeTimeProvider(Now);
        var log = new ListLogger();
        await using var api = new BenchTestApplication(_market, time: clock, log: log);
        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        _market.Data.LiquidationsFailure = true;
        int Written() => log.Entries.Count(entry => entry.Level == LogLevel.Warning && entry.Message.Contains("market-data service failed", StringComparison.Ordinal));

        for (int request = 0; request < 5; request++)
        {
            Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/liquidations")).StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
            clock.Advance(TimeSpan.FromSeconds(6));
        }

        int liquidations = Written();
        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/chart/liquidations?timeframe=1h")).StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        int chart = Written();
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/liquidations")).StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));

        Assert.That(liquidations, Is.EqualTo(1), "five failures of one route in half a minute, one entry");
        Assert.That(chart, Is.EqualTo(2), "another route has its own entry");
        Assert.That(Written(), Is.EqualTo(3), "a minute later the route is written again");
    }

    // Defects 3a and 3b: a process that never read the catalog refuses, in Russian.
    [Test]
    public async Task A_catalog_never_read_is_502_with_the_words_of_the_page()
    {
        _market.Data.Catalog = "not json";
        await using var api = new BenchTestApplication(_market, time: new FakeTimeProvider(Now));

        HttpResponseMessage response = await api.Http.GetAsync("/api/market/pairs/SOLUSDT");
        string body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        using var answer = JsonDocument.Parse(body);
        Assert.That(answer.RootElement.GetProperty("detail").GetString(), Is.EqualTo("Сервис данных не отвечает"));
        Assert.That(body, Does.Not.Contain("catalog"));
    }

    // Defect 3b: the stream of the live candle refuses as the other reads do, not with 500.
    [Test]
    public async Task The_live_candle_of_a_catalog_never_read_is_502_with_the_words_of_the_page()
    {
        _market.Data.Catalog = "not json";
        await using var api = new BenchTestApplication(_market, time: new FakeTimeProvider(Now));

        HttpResponseMessage response = await api.Http.GetAsync("/api/market/pairs/SOLUSDT/live?timeframe=1h");
        string body = await response.Content.ReadAsStringAsync();

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway), body);
        Assert.That(body, Does.Contain("Сервис данных не отвечает"));
    }

    // Defect 3b: the reads of the panels refuse with the same words.
    [Test]
    public async Task A_read_of_the_chart_that_fails_is_502_with_the_words_of_the_page()
    {
        var clock = new FakeTimeProvider(Now);
        await using var api = new BenchTestApplication(_market, time: clock);
        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        _market.Data.LiquidationsFailure = true;

        HttpResponseMessage response = await api.Http.GetAsync("/api/market/pairs/SOLUSDT/liquidations");
        using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Assert.That(answer.RootElement.GetProperty("detail").GetString(), Is.EqualTo("Сервис данных не отвечает"));
    }
}
