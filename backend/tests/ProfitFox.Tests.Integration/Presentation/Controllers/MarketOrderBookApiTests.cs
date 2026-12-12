using System.Diagnostics;
using System.Net;
using System.Text.Json;

using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Services.MarketData;
using ProfitFox.Tests.Integration.MarketData;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change add-pair-order-book, task 1.3: spec pair-order-book «Источник книги» and «Стакан в ответе API» over the API with
///     the fake market-data service, which answers the book of SOL in the shape of the real one.
/// </summary>
[NonParallelizable]
public sealed class MarketOrderBookApiTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);
    private static readonly TInvestSettings Shares = new TInvestSettings(Enabled: true, HistoryStart: new DateTimeOffset(2024, 11, 1, 0, 0, 0, TimeSpan.Zero));
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    private MarketDataServer _market = null!;

    // 12:02 in Moscow, 09:02 UTC.
    private static DateTimeOffset Now => Msk(Monday, 12, 2);

    // The book of SOL: mid 238.42, threshold 812 400 (steps from 0.81 million), asks of 0.84 and 2.4 million and a bid of 1.58
    // million.
    private static string Book =>
        $$"""
        {
          "time": "{{Text(Now.AddSeconds(-1))}}", "bid": 238.41, "ask": 238.43,
          "spread": 0.000084, "buySlippage": 0.00009, "sellSlippage": 0.00011, "bidReach": 0.17, "askReach": 0.16,
          "bands": [
            { "percent": 0.25, "bid": 1451220.29, "ask": 1549775.39 },
            { "percent": 0.5, "bid": 6081303.64, "ask": 6435122.9 },
            { "percent": 1, "bid": 11460000, "ask": 21400000 },
            { "percent": 2, "bid": 32770336.31, "ask": 24842492.26 },
            { "percent": 5, "bid": 36463616.79, "ask": 35903701.11 }
          ],
          "wallThreshold": 812400,
          "walls": [
            { "side": "ask", "price": 246.5, "startedAt": "{{Text(Now.AddHours(-3))}}", "endedAt": null, "end": null, "placed": 10000, "remaining": 9736.3, "filled": 263.7, "cancelled": 0, "fills": 4 },
            { "side": "ask", "price": 240, "startedAt": "{{Text(Now.AddMinutes(-6))}}", "endedAt": null, "end": null, "placed": 3500, "remaining": 3500, "filled": 0, "cancelled": 0, "fills": 0 },
            { "side": "bid", "price": 236, "startedAt": "{{Text(Now.AddHours(-2))}}", "endedAt": null, "end": null, "placed": 7000, "remaining": 6700, "filled": 200, "cancelled": 100, "fills": 9 }
          ]
        }
        """;

    [SetUp]
    public async Task Start()
    {
        await BenchDatabase.Reset();
        _market = await MarketDataServer.Start();
        _market.Data.Time = new FakeTimeProvider(Now);
        _market.Data.Schedule.AddRange(Weekdays(new DateOnly(2024, 11, 1), Monday.AddDays(7)).Select(day => new FakeScheduleDay(day)));
        _market.Data.OrderBooks["sol"] = Book;
    }

    [TearDown]
    public async Task Stop()
    {
        _market.Data.Outage = FakeOutage.None;
        await _market.DisposeAsync();
    }

    // Scenario «Книга пары».
    [Test]
    public async Task The_book_of_a_pair_has_its_time_four_bands_threshold_four_steps_and_open_walls()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/order-book");

        Assert.That(answer.GetProperty("symbol").GetString(), Is.EqualTo("SOLUSDT"));
        Assert.That(answer.GetProperty("time").GetInt64(), Is.EqualTo(Now.AddSeconds(-1).ToUnixTimeMilliseconds()));
        Assert.That(answer.GetProperty("mid").GetDouble(), Is.EqualTo(238.42d).Within(1e-9));
        Assert.That(answer.GetProperty("spread").GetDouble(), Is.EqualTo(0.000084d).Within(1e-12));
        JsonElement[] bands = [.. answer.GetProperty("bands").EnumerateArray()];
        Assert.That(bands.Select(band => band.GetProperty("percent").GetDouble()), Is.EqualTo(new[] { 0.5d, 1, 2, 5 }));
        Assert.That((bands[1].GetProperty("bid").GetDouble(), bands[1].GetProperty("ask").GetDouble()), Is.EqualTo((11_460_000d, 21_400_000d)));
        Assert.That(bands[1].GetProperty("reach").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(answer.GetProperty("wallThreshold").GetDouble(), Is.EqualTo(812_400d));
        Assert.That(answer.GetProperty("steps").EnumerateArray().Select(step => (step.GetProperty("multiplier").GetInt32(), step.GetProperty("size").GetDouble())), Is.EqualTo(new[] { (1, 810_000d), (2, 1_600_000d), (5, 4_100_000d), (10, 8_100_000d) }));
        Assert.That(answer.GetProperty("step").GetInt32(), Is.EqualTo(1));
        JsonElement[] walls = [.. answer.GetProperty("walls").EnumerateArray()];
        Assert.That(walls.Select(wall => (wall.GetProperty("side").GetString(), wall.GetProperty("price").GetDouble())), Is.EqualTo(new[] { ("ask", 246.5d), ("ask", 240d), ("bid", 236d) }));
        JsonElement bid = walls[2];
        Assert.That(bid.GetProperty("startedAt").GetInt64(), Is.EqualTo(Now.AddHours(-2).ToUnixTimeMilliseconds()));
        Assert.That(bid.GetProperty("endedAt").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(bid.GetProperty("status").GetString(), Is.EqualTo("standing"));
        Assert.That((bid.GetProperty("placed").GetDouble(), bid.GetProperty("remaining").GetDouble(), bid.GetProperty("filled").GetDouble(), bid.GetProperty("cancelled").GetDouble(), bid.GetProperty("fills").GetInt32()), Is.EqualTo((7000d, 6700d, 200d, 100d, 9)));
        Assert.That(bid.GetProperty("size").GetDouble(), Is.EqualTo(6700d * 236).Within(0.01));
        Assert.That(bid.GetProperty("placedUsd").GetDouble(), Is.EqualTo(7000d * 236).Within(0.01));
        Assert.That(bid.GetProperty("seconds").GetInt64(), Is.EqualTo(2 * 3600 - 1));
        Assert.That(bid.GetProperty("distance").GetDouble(), Is.EqualTo((236 - 238.42) / 238.42).Within(1e-9));
        JsonElement tiles = answer.GetProperty("tiles");
        Assert.That(tiles.GetProperty("open").GetInt32(), Is.EqualTo(3));
        Assert.That(tiles.GetProperty("nearestAsk").GetProperty("price").GetDouble(), Is.EqualTo(240d));
        Assert.That(tiles.GetProperty("largest").GetProperty("price").GetDouble(), Is.EqualTo(246.5d));
        Assert.That(Math.Round(answer.GetProperty("gap").GetDouble() * 100, 1), Is.EqualTo(1.7));
    }

    // Requirement «Наименьший размер стены» over the API: the step chosen counts the tiles and the walls.
    [Test]
    public async Task A_step_leaves_out_the_walls_smaller_than_it()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/order-book?step=2");

        Assert.That(answer.GetProperty("step").GetInt32(), Is.EqualTo(2));
        Assert.That(answer.GetProperty("walls").EnumerateArray().Select(wall => wall.GetProperty("price").GetDouble()), Is.EqualTo(new[] { 246.5d }));
        Assert.That(answer.GetProperty("tiles").GetProperty("open").GetInt32(), Is.EqualTo(1));
    }

    // Scenario «Книга не собрана».
    [Test]
    public async Task A_book_that_is_not_collected_has_no_time_no_bands_and_no_walls()
    {
        _market.Data.OrderBooks.Remove("sol");
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/order-book");

        Assert.That(answer.GetProperty("time").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That((answer.GetProperty("bands").GetArrayLength(), answer.GetProperty("walls").GetArrayLength(), answer.GetProperty("steps").GetArrayLength()), Is.EqualTo((0, 0, 0)));
        Assert.That((answer.GetProperty("tiles").ValueKind, answer.GetProperty("wallThreshold").ValueKind), Is.EqualTo((JsonValueKind.Null, JsonValueKind.Null)));
    }

    // Scenario «Акция»; a pair outside the set is 404 too.
    [Test]
    public async Task A_share_and_an_unknown_pair_are_404()
    {
        await using BenchTestApplication api = Api();

        foreach (string symbol in new[] { "SBER", "NOSUCHUSDT" })
        {
            HttpResponseMessage response = await api.Http.GetAsync($"/api/market/pairs/{symbol}/order-book");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), symbol);
            Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain($"{symbol} нет среди"), "the pair is not found, not the route");
        }

        Assert.That(_market.Data.RestRequests, Has.None.StartsWith("order-book"));
    }

    // Scenario «Две страницы одной пары», and the book kept no longer than 3 seconds.
    [Test]
    public async Task Two_pages_of_a_pair_in_one_second_make_one_read_of_the_book_and_it_is_kept_3_seconds()
    {
        var time = new FakeTimeProvider(Now);
        await using var api = new BenchTestApplication(_market, time: time, shares: Shares);

        await Task.WhenAll(Answer(api, "/api/market/pairs/SOLUSDT/order-book"), Answer(api, "/api/market/pairs/SOLUSDT/order-book?step=5"));
        time.Advance(TimeSpan.FromSeconds(2));
        await Answer(api, "/api/market/pairs/SOLUSDT/order-book");
        int kept = Reads();
        time.Advance(TimeSpan.FromSeconds(2));
        await Answer(api, "/api/market/pairs/SOLUSDT/order-book");

        Assert.That((kept, Reads()), Is.EqualTo((1, 2)));
    }

    // Requirement «Вкладка без книги» over the API: a failure of the service is 502 «Сервис данных не отвечает».
    [Test]
    public async Task A_failure_of_the_service_is_502()
    {
        _market.Data.OrderBookFailure = 500;
        await using BenchTestApplication api = Api();

        HttpResponseMessage response = await api.Http.GetAsync("/api/market/pairs/SOLUSDT/order-book");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("Сервис данных не отвечает"));
    }

    // Spec pair-page-layout «Общий срок запроса страницы пары»: a silent service is 502 within 14 seconds.
    [Test]
    public async Task A_silent_service_is_502_within_15_seconds()
    {
        await _market.DisposeAsync();
        _market = await MarketDataServer.Start(sockets: true);
        _market.Data.OrderBooks["sol"] = Book;
        await using var api = new BenchTestApplication(_market);
        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        _market.Data.OutageAfterCatalog = true;
        _market.Data.Outage = FakeOutage.Hang;

        var watch = Stopwatch.StartNew();
        HttpResponseMessage response = await api.Http.GetAsync("/api/market/pairs/SOLUSDT/order-book");

        Assert.That(watch.Elapsed, Is.LessThan(Limit));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
    }

    private int Reads()
    {
        lock (_market.Data.RestRequests)
        {
            return _market.Data.RestRequests.Count(request => request == "order-book sol");
        }
    }

    private static async Task<JsonElement> Answer(BenchTestApplication api, string path)
    {
        HttpResponseMessage response = await api.Http.GetAsync(path);
        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        using var answer = JsonDocument.Parse(body);
        return answer.RootElement.Clone();
    }

    private static string Text(DateTimeOffset moment)
    {
        return moment.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss+00:00", System.Globalization.CultureInfo.InvariantCulture);
    }

    private BenchTestApplication Api()
    {
        return new BenchTestApplication(_market, time: new FixedTime(Now), shares: Shares);
    }
}
