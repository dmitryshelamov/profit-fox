using System.Globalization;
using System.Net;
using System.Text.Json;

using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Services.MarketData;
using ProfitFox.Tests.Integration.MarketData;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change add-pair-order-book, task 6.1: the walls of a page of the chart over the API (design.md, decision 7; spec
///     pair-indicators «Стены стакана на графике»): the open walls not smaller than the threshold of the pair and the ended
///     ones that stood half a candle and 5 minutes at least, their start and end on the candles, the 300 largest, pages by
///     before; the fake market-data service keeps the walls of SOL.
/// </summary>
[NonParallelizable]
public sealed class MarketChartWallsApiTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);
    private static readonly TInvestSettings Shares = new TInvestSettings(Enabled: true, HistoryStart: new DateTimeOffset(2024, 11, 1, 0, 0, 0, TimeSpan.Zero));
    private MarketDataServer _market = null!;

    // 15:02 in Moscow, 12:02 UTC.
    private static DateTimeOffset Now => Msk(Monday, 15, 2);

    private static DateTimeOffset Hour => new DateTimeOffset(Now.UtcTicks - (Now.UtcTicks % TimeSpan.TicksPerHour), TimeSpan.Zero);

    [SetUp]
    public async Task Start()
    {
        await BenchDatabase.Reset();
        _market = await MarketDataServer.Start();
        _market.Data.Time = new FakeTimeProvider(Now);
        _market.Data.Schedule.AddRange(Weekdays(new DateOnly(2024, 11, 1), Monday.AddDays(7)).Select(day => new FakeScheduleDay(day)));
        _market.Data.OrderBooks["sol"] = Book([]);
    }

    [TearDown]
    public async Task Stop()
    {
        await _market.DisposeAsync();
    }

    // Scenario «Стена на часовом графике»: from the candle it started in to the candle it ended in.
    [Test]
    public async Task An_ended_wall_stands_from_the_candle_of_its_start_to_that_of_its_end()
    {
        _market.Data.Walls["sol"] = [new FakeWall("ask", 246.5m, Hour.AddHours(-4).AddMinutes(20), Hour.AddMinutes(-20), "cancelled", Placed: 10_000m, Cancelled: 10_000m)];
        await using BenchTestApplication api = Api();

        JsonElement wall = (await Walls(api, "timeframe=1h")).Single();

        Assert.That(wall.GetProperty("time").GetInt64(), Is.EqualTo(Hour.AddHours(-4).ToUnixTimeMilliseconds()));
        Assert.That(wall.GetProperty("until").GetInt64(), Is.EqualTo(Hour.AddHours(-1).ToUnixTimeMilliseconds()));
        JsonElement detail = wall.GetProperty("wall");
        Assert.That((detail.GetProperty("price").GetDouble(), detail.GetProperty("status").GetString()), Is.EqualTo((246.5, "cancelled")));
        Assert.That(detail.GetProperty("startedAt").GetInt64(), Is.EqualTo(Hour.AddHours(-4).AddMinutes(20).ToUnixTimeMilliseconds()));
    }

    // The card of an ended wall (owner's word 2026-12-12 «Да, показывать»): what remained is that of the service.
    [Test]
    public async Task The_card_of_an_ended_wall_has_the_remaining_of_the_service()
    {
        _market.Data.Walls["sol"] = [new FakeWall("ask", 246.5m, Hour.AddHours(-4).AddMinutes(20), Hour.AddMinutes(-20), "cancelled", Placed: 10_000m, Remaining: 600m, Cancelled: 9_400m)];
        await using BenchTestApplication api = Api();

        JsonElement detail = (await Walls(api, "timeframe=1h")).Single().GetProperty("wall");

        Assert.That((detail.GetProperty("remaining").GetDouble(), detail.GetProperty("remainingUsd").GetDouble()), Is.EqualTo((600d, 600d * 246.5)));
        Assert.That(detail.GetProperty("size").GetDouble(), Is.EqualTo(10_000d * 246.5).Within(0.01));
    }

    // Scenario «Короткая кончившаяся стена» and the floor of half a candle on 1h.
    [Test]
    public async Task An_ended_wall_shorter_than_half_a_candle_is_not_drawn()
    {
        _market.Data.Walls["sol"] =
        [
            new FakeWall("ask", 250m, Hour.AddHours(-3), Hour.AddHours(-3).AddMinutes(12), "cancelled", Placed: 10_000m),
            new FakeWall("ask", 251m, Hour.AddHours(-3), Hour.AddHours(-3).AddMinutes(31), "cancelled", Placed: 10_000m)
        ];
        await using BenchTestApplication api = Api();

        JsonElement[] walls = await Walls(api, "timeframe=1h");

        Assert.That(walls.Select(wall => wall.GetProperty("wall").GetProperty("price").GetDouble()), Is.EqualTo(new[] { 251d }));
    }

    // Scenario «Короткие стены на пятиминутном графике»: the floor is 5 minutes, not half a candle of 2.5 minutes.
    [Test]
    public async Task On_5m_an_ended_wall_of_3_minutes_is_not_drawn_and_one_of_6_is()
    {
        _market.Data.Walls["sol"] =
        [
            new FakeWall("ask", 250m, Hour.AddMinutes(-40), Hour.AddMinutes(-37), "cancelled", Placed: 10_000m),
            new FakeWall("ask", 251m, Hour.AddMinutes(-40), Hour.AddMinutes(-34), "cancelled", Placed: 10_000m)
        ];
        await using BenchTestApplication api = Api();

        JsonElement[] walls = await Walls(api, "timeframe=5m");

        Assert.That(walls.Select(wall => wall.GetProperty("wall").GetProperty("price").GetDouble()), Is.EqualTo(new[] { 251d }));
    }

    // Scenario «Свежая открытая стена» and the open walls of the book now: those not smaller than the threshold, to the edge.
    [Test]
    public async Task The_open_walls_of_the_book_now_not_smaller_than_the_threshold_stand_to_the_right_edge()
    {
        _market.Data.OrderBooks["sol"] = Book(
        [
            Open("bid", 236m, 7000m, Now.AddMinutes(-6)),
            Open("bid", 235m, 7000m, Now.AddMinutes(-2)),
            Open("ask", 240m, 3000m, Now.AddHours(-2))
        ]);
        await using BenchTestApplication api = Api();

        JsonElement[] walls = await Walls(api, "timeframe=1h");

        Assert.That(walls.Select(wall => wall.GetProperty("wall").GetProperty("price").GetDouble()), Is.EquivalentTo(new[] { 236d, 235d }), "0.72 million is under the threshold of 0.8124");
        Assert.That(walls.Select(wall => wall.GetProperty("until").ValueKind), Is.All.EqualTo(JsonValueKind.Null));
        Assert.That(walls.Single(wall => wall.GetProperty("wall").GetProperty("price").GetDouble() == 236).GetProperty("time").GetInt64(), Is.EqualTo(Hour.AddHours(-1).ToUnixTimeMilliseconds()), "12:02 less 6 minutes is in the candle of 11:00");
    }

    // An open wall the history tells and the book now too is drawn once.
    [Test]
    public async Task An_open_wall_of_the_history_and_the_book_is_one()
    {
        DateTimeOffset started = Now.AddHours(-2);
        _market.Data.OrderBooks["sol"] = Book([Open("bid", 236m, 7000m, started)]);
        _market.Data.Walls["sol"] = [new FakeWall("bid", 236m, started, Placed: 7000m)];
        await using BenchTestApplication api = Api();

        Assert.That(await Walls(api, "timeframe=1h"), Has.Length.EqualTo(1));
    }

    // «Отрезков на экране MUST быть не больше 300: остаются крупнейшие».
    [Test]
    public async Task A_page_has_the_300_largest_walls()
    {
        _market.Data.Walls["sol"] = [.. Enumerable.Range(1, 320).Select(index => new FakeWall("ask", 240m + index, Hour.AddHours(-10), Hour.AddHours(-9), "cancelled", Placed: 1000m * index))];
        await using BenchTestApplication api = Api();

        JsonElement[] walls = await Walls(api, "timeframe=1h");

        Assert.That(walls, Has.Length.EqualTo(300));
        Assert.That(walls.Select(wall => wall.GetProperty("wall").GetProperty("price").GetDouble()).Min(), Is.EqualTo(240d + 21));
    }

    // Second review, finding C: the 300 largest of the whole window, past the walls one read of the service holds.
    [Test]
    public async Task A_page_has_the_300_largest_walls_of_its_whole_window_past_5000()
    {
        _market.Data.Walls["sol"] =
        [
            .. Enumerable.Range(1, 5000).Select(index => new FakeWall("ask", 240m + (index / 100m), Hour.AddMinutes(-5 * index), Hour.AddMinutes((-5 * index) + 60), "cancelled", Placed: 4000m)),
            .. Enumerable.Range(1, 300).Select(index => new FakeWall("bid", 200m + (index / 100m), Hour.AddMinutes((-5 * 5000) - (5 * index)), Hour.AddMinutes((-5 * 5000) - (5 * index) + 60), "cancelled", Placed: 20_000m))
        ];
        await using BenchTestApplication api = Api();

        JsonElement[] walls = await Walls(api, "timeframe=1h");

        Assert.That(walls, Has.Length.EqualTo(300));
        Assert.That(walls.Select(wall => wall.GetProperty("wall").GetProperty("side").GetString()), Is.All.EqualTo("bid"), "the 300 walls of 4 million are the oldest of the window");
        Assert.That(Queries(), Has.Count.LessThanOrEqualTo(8), "the reads stay few");
    }

    // Scenario «Прокрутка назад»: an earlier page is the window of 500 candles before its end, without the book now.
    [Test]
    public async Task An_earlier_page_has_the_walls_of_its_window_and_asks_the_service_for_it()
    {
        DateTimeOffset end = Hour.AddHours(-500);
        _market.Data.OrderBooks["sol"] = Book([Open("bid", 236m, 7000m, Now.AddMinutes(-30))]);
        _market.Data.Walls["sol"] =
        [
            new FakeWall("ask", 250m, end.AddHours(-10), end.AddHours(-9), "filled", Placed: 10_000m, Filled: 10_000m),
            new FakeWall("ask", 251m, Hour.AddHours(-3), Hour.AddHours(-2), "filled", Placed: 10_000m, Filled: 10_000m)
        ];
        await using BenchTestApplication api = Api();

        JsonElement[] walls = await Walls(api, $"timeframe=1h&before={end.ToUnixTimeMilliseconds()}");

        Assert.That(walls.Select(wall => wall.GetProperty("wall").GetProperty("price").GetDouble()), Is.EqualTo(new[] { 250d }));
        string query = Queries().Single();
        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> asked = QueryHelpers.ParseQuery(query[query.IndexOf('?')..]);
        Assert.That((Moment(asked["from"]!), Moment(asked["to"]!)), Is.EqualTo((end.AddHours(-500), end)));
        Assert.That(asked["minSeconds"].ToString(), Is.EqualTo("1800"));
    }

    [Test]
    public async Task A_share_has_no_walls_an_unknown_pair_is_404_a_timeframe_outside_the_five_422_and_a_failure_502()
    {
        await using BenchTestApplication api = Api();

        JsonElement share = await Answer(api, "/api/market/pairs/SBER/chart/walls?timeframe=1h");
        Assert.That(share.GetProperty("walls").GetArrayLength(), Is.Zero);
        Assert.That((await api.Http.GetAsync("/api/market/pairs/NOSUCHUSDT/chart/walls?timeframe=1h")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/chart/walls?timeframe=2h")).StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity));
        _market.Data.OrderBookFailure = 500;
        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/chart/walls?timeframe=1h")).StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
    }

    [Test]
    public async Task The_answer_has_the_threshold_of_the_pair()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/chart/walls?timeframe=1h");

        Assert.That(answer.GetProperty("wallThreshold").GetDouble(), Is.EqualTo(812_400d));
    }

    private static string Book(IEnumerable<string> walls)
    {
        return $$"""
            {
              "time": "{{Text(Now.AddSeconds(-1))}}", "bid": 238.41, "ask": 238.43, "spread": 0.000084, "buySlippage": null, "sellSlippage": null,
              "bidReach": null, "askReach": null, "bands": [], "wallThreshold": 812400,
              "walls": [ {{string.Join(", ", walls)}} ]
            }
            """;
    }

    private static string Open(string side, decimal price, decimal coins, DateTimeOffset started)
    {
        return $$"""{ "side": "{{side}}", "price": {{price.ToString(CultureInfo.InvariantCulture)}}, "startedAt": "{{Text(started)}}", "endedAt": null, "end": null, "placed": {{coins.ToString(CultureInfo.InvariantCulture)}}, "remaining": {{coins.ToString(CultureInfo.InvariantCulture)}}, "filled": 0, "cancelled": 0, "fills": 0 }""";
    }

    private List<string> Queries()
    {
        lock (_market.Data.RestRequests)
        {
            return [.. _market.Data.RestQueries.Where(query => query.Contains("/order-book/walls", StringComparison.Ordinal))];
        }
    }

    private static DateTimeOffset Moment(string text)
    {
        return DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
    }

    private static string Text(DateTimeOffset moment)
    {
        return moment.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss+00:00", CultureInfo.InvariantCulture);
    }

    private async Task<JsonElement[]> Walls(BenchTestApplication api, string query)
    {
        return [.. (await Answer(api, $"/api/market/pairs/SOLUSDT/chart/walls?{query}")).GetProperty("walls").EnumerateArray()];
    }

    private static async Task<JsonElement> Answer(BenchTestApplication api, string path)
    {
        HttpResponseMessage response = await api.Http.GetAsync(path);
        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        using var answer = JsonDocument.Parse(body);
        return answer.RootElement.Clone();
    }

    private BenchTestApplication Api()
    {
        return new BenchTestApplication(_market, time: new FixedTime(Now), shares: Shares);
    }
}
