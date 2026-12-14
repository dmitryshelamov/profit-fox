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
///     Change add-pair-order-book, task 3.1: the history of walls of a pair over the API (spec pair-order-book «Таблица
///     «Открытые / История»», design.md, decision 4) and the walls of the last hour in the tiles of the book («Движение за
///     час»), with the fake market-data service keeping the walls of SOL.
/// </summary>
[NonParallelizable]
public sealed class MarketBookWallsApiTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);
    private static readonly TInvestSettings Shares = new TInvestSettings(Enabled: true, HistoryStart: new DateTimeOffset(2024, 11, 1, 0, 0, 0, TimeSpan.Zero));
    private MarketDataServer _market = null!;

    private static DateTimeOffset Now => Msk(Monday, 12, 2);

    // The book of SOL: mid 238.42, threshold 812 400 — steps from 0.81 million —, no open walls.
    private static string Book => BookAt(Now.AddSeconds(-1));

    private static string BookAt(DateTimeOffset time)
    {
        return $$"""
            {
              "time": "{{Text(time)}}", "bid": 238.41, "ask": 238.43, "spread": 0.000084, "buySlippage": 0.00009, "sellSlippage": 0.00011,
              "bidReach": null, "askReach": null,
              "bands": [ { "percent": 0.5, "bid": 1, "ask": 2 }, { "percent": 1, "bid": 1, "ask": 2 }, { "percent": 2, "bid": 1, "ask": 2 }, { "percent": 5, "bid": 1, "ask": 2 } ],
              "wallThreshold": 812400, "walls": []
            }
            """;
    }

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
        await _market.DisposeAsync();
    }

    // Requirement «Таблица «Открытые / История»»: 50 a page from the latest start back.
    [Test]
    public async Task A_page_of_the_history_has_50_walls_from_the_latest_start_back()
    {
        _market.Data.Walls["sol"] = [.. Enumerable.Range(1, 120).Select(Ended)];
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/order-book/walls");

        Assert.That((answer.GetProperty("pageSize").GetInt32(), answer.GetProperty("next").ValueKind), Is.EqualTo((50, JsonValueKind.String)));
        JsonElement[] items = [.. answer.GetProperty("items").EnumerateArray()];
        Assert.That(items.Select(item => item.GetProperty("startedAt").GetInt64()), Is.EqualTo(Enumerable.Range(1, 50).Select(minutes => Now.AddMinutes(-minutes).ToUnixTimeMilliseconds())));
        JsonElement first = items[0];
        Assert.That((first.GetProperty("status").GetString(), first.GetProperty("remaining").GetDouble(), first.GetProperty("remainingUsd").GetDouble()), Is.EqualTo(("cancelled", 0d, 0d)));
        Assert.That(first.GetProperty("placedUsd").GetDouble(), Is.EqualTo(4000d * 240).Within(0.01));
        Assert.That(first.GetProperty("distance").GetDouble(), Is.EqualTo((240 - 238.42) / 238.42).Within(1e-9));
        Assert.That(first.GetProperty("seconds").GetInt64(), Is.EqualTo(30));
        // The window ends at the next step of 15 seconds (second review, finding D).
        Assert.That(Queries().Select(query => Moment(query, "from")), Has.Member(Now.AddSeconds(15).AddDays(-90)), "the history is that of 90 days");
    }

    // Scenario «Снятая стена» (owner's word 2026-12-12 «Да, показывать»): what remained of an ended wall is that of the
    // service, in coins and dollars, and the row balances: placed = remaining + filled + cancelled.
    [Test]
    public async Task An_ended_wall_shows_the_remaining_of_the_service_and_its_row_balances()
    {
        _market.Data.Walls["sol"] = [new FakeWall("ask", 240m, Now.AddMinutes(-10), Now.AddMinutes(-3), "cancelled", Placed: 4000m, Remaining: 250m, Filled: 100m, Cancelled: 3650m, Fills: 2)];
        await using BenchTestApplication api = Api();

        JsonElement wall = (await Answer(api, "/api/market/pairs/SOLUSDT/order-book/walls")).GetProperty("items").EnumerateArray().Single();

        Assert.That((wall.GetProperty("remaining").GetDouble(), wall.GetProperty("remainingUsd").GetDouble()), Is.EqualTo((250d, 250d * 240)));
        double balance = wall.GetProperty("remainingUsd").GetDouble() + wall.GetProperty("filledUsd").GetDouble() + wall.GetProperty("cancelledUsd").GetDouble();
        Assert.That(wall.GetProperty("placedUsd").GetDouble(), Is.EqualTo(balance).Within(0.01));
        Assert.That(wall.GetProperty("size").GetDouble(), Is.EqualTo(4000d * 240).Within(0.01), "the size of an ended wall is what was placed");
    }

    // Scenario «Вторая страница истории».
    [Test]
    public async Task The_second_page_has_the_walls_51_to_100()
    {
        _market.Data.Walls["sol"] = [.. Enumerable.Range(1, 120).Select(Ended)];
        await using BenchTestApplication api = Api();

        JsonElement first = await Answer(api, "/api/market/pairs/SOLUSDT/order-book/walls");

        // Second review, finding J: a page goes on from the cursor of the one before.
        JsonElement answer = await Answer(api, $"/api/market/pairs/SOLUSDT/order-book/walls?after={Uri.EscapeDataString(first.GetProperty("next").GetString()!)}");

        Assert.That(answer.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("startedAt").GetInt64()), Is.EqualTo(Enumerable.Range(51, 50).Select(minutes => Now.AddMinutes(-minutes).ToUnixTimeMilliseconds())));
        Assert.That(answer.GetProperty("next").ValueKind, Is.EqualTo(JsonValueKind.String));
        JsonElement last = await Answer(api, $"/api/market/pairs/SOLUSDT/order-book/walls?after={Uri.EscapeDataString(answer.GetProperty("next").GetString()!)}");
        Assert.That((last.GetProperty("items").GetArrayLength(), last.GetProperty("next").ValueKind), Is.EqualTo((20, JsonValueKind.Null)));
    }

    // Second review, finding J: walls that enter the history while page 1 is on screen do not repeat its rows on page 2.
    [Test]
    public async Task Walls_entering_the_history_do_not_repeat_the_rows_of_the_page_before()
    {
        var time = new FakeTimeProvider(Now);
        _market.Data.Walls["sol"] = [.. Enumerable.Range(10, 120).Select(Ended)];
        await using var api = new BenchTestApplication(_market, time: time, shares: Shares);
        JsonElement first = await Answer(api, "/api/market/pairs/SOLUSDT/order-book/walls");
        long[] shown = [.. first.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("startedAt").GetInt64())];
        _market.Data.Walls["sol"].AddRange(Enumerable.Range(1, 3).Select(Ended));
        time.Advance(TimeSpan.FromSeconds(20));

        JsonElement second = await Answer(api, $"/api/market/pairs/SOLUSDT/order-book/walls?after={Uri.EscapeDataString(first.GetProperty("next").GetString()!)}");

        long[] next = [.. second.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("startedAt").GetInt64())];
        Assert.That(next.Intersect(shown), Is.Empty);
        Assert.That(next[0], Is.EqualTo(Now.AddMinutes(-60).ToUnixTimeMilliseconds()));
    }

    // Third review, finding L: 50 bids and 50 asks start in one second, one wall before them — three pages, every wall once,
    // the history ends only after the last.
    [Test]
    public async Task Walls_of_one_second_across_pages_are_each_shown_once_and_the_history_does_not_end_early()
    {
        DateTimeOffset start = Now.AddMinutes(-30);
        _market.Data.Walls["sol"] =
        [
            .. Enumerable.Range(0, 50).Select(index => Ended(30) with { Side = "bid", Price = 230m + (index / 100m), StartedAt = start }),
            .. Enumerable.Range(0, 50).Select(index => Ended(30) with { Side = "ask", Price = 240m + (index / 100m), StartedAt = start }),
            Ended(60)
        ];
        await using BenchTestApplication api = Api();

        List<JsonElement[]> pages = await AllPages(api);

        Assert.That(pages.Select(page => page.Length), Is.EqualTo(new[] { 50, 50, 1 }));
        string[] keys = [.. pages.SelectMany(page => page).Select(Key)];
        Assert.That(keys.Distinct().Count(), Is.EqualTo(101));
        // The order of the service: the latest start first, the bids before the asks, each from the highest price.
        Assert.That(pages[0].Select(row => row.GetProperty("price").GetDouble()), Is.EqualTo(Enumerable.Range(0, 50).Select(index => 230 + ((49 - index) / 100d))).Within(1e-9));
        Assert.That(pages[0].Select(row => row.GetProperty("side").GetString()), Is.All.EqualTo("bid"));
    }

    // Third review, finding L: the cursor is the last of 50 walls of one second; the second before has 10 bids and 50 asks —
    // none of them is skipped.
    [Test]
    public async Task No_wall_of_the_second_after_the_cursor_is_skipped()
    {
        DateTimeOffset first = Now.AddMinutes(-30);
        DateTimeOffset second = first.AddSeconds(-1);
        _market.Data.Walls["sol"] =
        [
            .. Enumerable.Range(0, 50).Select(index => Ended(30) with { Side = "ask", Price = 250m + (index / 100m), StartedAt = first }),
            .. Enumerable.Range(0, 10).Select(index => Ended(30) with { Side = "bid", Price = 230m + (index / 100m), StartedAt = second }),
            .. Enumerable.Range(0, 50).Select(index => Ended(30) with { Side = "ask", Price = 240m + (index / 100m), StartedAt = second })
        ];
        await using BenchTestApplication api = Api();

        List<JsonElement[]> pages = await AllPages(api);

        Assert.That(pages.Select(page => page.Length), Is.EqualTo(new[] { 50, 50, 10 }));
        Assert.That(pages.SelectMany(page => page).Select(Key).Distinct().Count(), Is.EqualTo(110));
    }

    // Second review, finding J: a cursor that is not one is refused, and no page number reads the history in a loop.
    [Test]
    public async Task A_cursor_that_is_not_one_is_422_and_a_page_number_is_not_read()
    {
        _market.Data.Walls["sol"] = [.. Enumerable.Range(1, 10).Select(Ended)];
        await using BenchTestApplication api = Api();

        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/order-book/walls?after=nonsense")).StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity));
        JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/order-book/walls?page=100000");
        Assert.That(answer.GetProperty("items").GetArrayLength(), Is.EqualTo(10), "a page number is no part of the request");
        Assert.That(Queries(), Has.Count.EqualTo(2));
    }

    // The number on the switch: the walls of the last 24 hours.
    [Test]
    public async Task The_answer_tells_how_many_walls_stood_in_the_last_24_hours()
    {
        _market.Data.Walls["sol"] = [.. Enumerable.Range(1, 30).Select(Ended), .. Enumerable.Range(0, 5).Select(day => Ended(60 * 24 * (day + 2)))];
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/order-book/walls");

        Assert.That((answer.GetProperty("lastDay").GetInt32(), answer.GetProperty("lastDayMore").GetBoolean()), Is.EqualTo((30, false)));
    }

    // Scenario «Больше тысячи за сутки».
    [Test]
    public async Task More_than_a_thousand_walls_in_24_hours_are_a_thousand_and_more()
    {
        _market.Data.Walls["sol"] = [.. Enumerable.Range(1, 1001).Select(index => Ended(index) with { StartedAt = Now.AddSeconds(-60 * index / 2), EndedAt = Now.AddSeconds((-60 * index / 2) + 30) })];
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/order-book/walls");

        Assert.That((answer.GetProperty("lastDay").GetInt32(), answer.GetProperty("lastDayMore").GetBoolean()), Is.EqualTo((1000, true)));
    }

    // Requirement «Наименьший размер стены»: the step goes to the service as minTurnover.
    [Test]
    public async Task The_step_goes_to_the_service_as_the_least_turnover()
    {
        _market.Data.Walls["sol"] = [Ended(1), Ended(2) with { Placed = 8000m }];
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/order-book/walls?step=2");

        Assert.That(answer.GetProperty("items").GetArrayLength(), Is.EqualTo(1), "only the wall of 1.92 million is not smaller than 1.6 million");
        Assert.That(Queries().Select(query => QueryHelpers.ParseQuery(query[query.IndexOf('?')..])["minTurnover"].ToString()), Is.All.EqualTo("1600000"));
    }

    [Test]
    public async Task A_share_and_an_unknown_pair_are_404()
    {
        await using BenchTestApplication api = Api();

        foreach (string symbol in new[] { "SBER", "NOSUCHUSDT" })
        {
            HttpResponseMessage response = await api.Http.GetAsync($"/api/market/pairs/{symbol}/order-book/walls");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), symbol);
            Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain($"{symbol} нет среди"), "the pair is not found, not the route");
        }
    }

    [Test]
    public async Task A_failure_of_the_service_is_502()
    {
        _market.Data.OrderBookFailure = 500;
        await using BenchTestApplication api = Api();

        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/order-book/walls")).StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
    }

    // Scenario «Движение за час» over the API: the tiles count the walls of the last hour not smaller than the step.
    [Test]
    public async Task The_tiles_of_the_book_count_the_walls_placed_and_cancelled_in_the_last_hour()
    {
        _market.Data.Walls["sol"] =
        [
            .. Enumerable.Range(0, 3).Select(index => new FakeWall("ask", 250m + index, Now.AddMinutes(-10 - index), Placed: 4000m)),
            new FakeWall("bid", 230m, Now.AddMinutes(-40), Now.AddMinutes(-20), "cancelled", Placed: 4000m, Cancelled: 4000m),
            new FakeWall("bid", 229m, Now.AddMinutes(-50), Now.AddMinutes(-30), "filled", Placed: 4000m, Filled: 4000m),
            new FakeWall("ask", 255m, Now.AddHours(-5), Now.AddMinutes(-5), "cancelled", Placed: 4000m, Cancelled: 4000m),
            new FakeWall("ask", 256m, Now.AddHours(-5), Now.AddHours(-2), "cancelled", Placed: 4000m, Cancelled: 4000m),
            new FakeWall("ask", 257m, Now.AddMinutes(-15), Now.AddMinutes(-5), "cancelled", Placed: 100m, Cancelled: 100m)
        ];
        await using BenchTestApplication api = Api();

        JsonElement tiles = (await Answer(api, "/api/market/pairs/SOLUSDT/order-book")).GetProperty("tiles");

        Assert.That((tiles.GetProperty("placedLastHour").GetInt32(), tiles.GetProperty("cancelledLastHour").GetInt32()), Is.EqualTo((5, 2)));
        string query = Queries().Single();
        // The book of 09:01:59 is in the step of 15 seconds that ends at 09:02:00; the window reaches a step before the hour.
        Assert.That(Moment(query, "from"), Is.EqualTo(Now.AddHours(-1).AddSeconds(-15)));
        Assert.That(QueryHelpers.ParseQuery(query[query.IndexOf('?')..])["minTurnover"].ToString(), Is.EqualTo("810000"));
    }

    // A failure of the history leaves the book: the counts of the hour are empty.
    [Test]
    public async Task A_failure_of_the_history_leaves_the_book_without_the_counts_of_the_hour()
    {
        _market.Data.FailWhen = path => path.EndsWith("/order-book/walls", StringComparison.Ordinal);
        await using BenchTestApplication api = Api();

        JsonElement tiles = (await Answer(api, "/api/market/pairs/SOLUSDT/order-book")).GetProperty("tiles");

        Assert.That((tiles.GetProperty("placedLastHour").ValueKind, tiles.GetProperty("cancelledLastHour").ValueKind), Is.EqualTo((JsonValueKind.Null, JsonValueKind.Null)));
    }

    // Second review, finding D (design.md, decision 4): the walls of the last hour are read once in 15 seconds, while the book
    // moves on second by second.
    [Test]
    public async Task The_walls_of_the_hour_are_read_once_in_15_seconds_while_the_book_moves()
    {
        var time = new FakeTimeProvider(Now);
        _market.Data.OrderBooks["sol"] = BookAt(Now.AddSeconds(1));
        await using var api = new BenchTestApplication(_market, time: time, shares: Shares);
        await Answer(api, "/api/market/pairs/SOLUSDT/order-book");
        time.Advance(TimeSpan.FromSeconds(10));
        _market.Data.OrderBooks["sol"] = BookAt(Now.AddSeconds(11));

        await Answer(api, "/api/market/pairs/SOLUSDT/order-book");

        Assert.That(Queries(), Has.Count.EqualTo(1));
    }

    // Second review, finding D: a page of the history asked again within 15 seconds reads nothing of the service.
    [Test]
    public async Task A_page_of_the_history_asked_again_within_15_seconds_reads_nothing()
    {
        var time = new FakeTimeProvider(Now);
        _market.Data.Walls["sol"] = [.. Enumerable.Range(1, 10).Select(Ended)];
        await using var api = new BenchTestApplication(_market, time: time, shares: Shares);
        await Answer(api, "/api/market/pairs/SOLUSDT/order-book/walls");
        int first = Queries().Count;
        time.Advance(TimeSpan.FromSeconds(10));

        await Answer(api, "/api/market/pairs/SOLUSDT/order-book/walls");

        Assert.That(Queries(), Has.Count.EqualTo(first));
    }

    // Every page of the history, each from the cursor of the one before.
    private static async Task<List<JsonElement[]>> AllPages(BenchTestApplication api)
    {
        List<JsonElement[]> pages = [];
        string? after = null;
        do
        {
            JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/order-book/walls" + (after is null ? "" : $"?after={Uri.EscapeDataString(after)}"));
            pages.Add([.. answer.GetProperty("items").EnumerateArray()]);
            after = answer.GetProperty("next").ValueKind == JsonValueKind.String ? answer.GetProperty("next").GetString() : null;
        }
        while (after is not null && pages.Count < 10);

        return pages;
    }

    private static string Key(JsonElement row)
    {
        return $"{row.GetProperty("startedAt").GetInt64()}|{row.GetProperty("side").GetString()}|{row.GetProperty("price").GetDouble()}";
    }

    // A wall ended `minutes` minutes ago after 30 seconds, at 240.00, placed 4000 SOL (0.96 million), cancelled.
    private static FakeWall Ended(int minutes)
    {
        return new FakeWall("ask", 240m, Now.AddMinutes(-minutes), Now.AddMinutes(-minutes).AddSeconds(30), "cancelled", Placed: 4000m, Cancelled: 4000m);
    }

    private List<string> Queries()
    {
        lock (_market.Data.RestRequests)
        {
            return [.. _market.Data.RestQueries.Where(query => query.Contains("/order-book/walls", StringComparison.Ordinal))];
        }
    }

    private static DateTimeOffset Moment(string query, string name)
    {
        return DateTimeOffset.Parse(QueryHelpers.ParseQuery(query[query.IndexOf('?')..])[name]!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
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
        return moment.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss+00:00", CultureInfo.InvariantCulture);
    }

    private BenchTestApplication Api()
    {
        return new BenchTestApplication(_market, time: new FixedTime(Now), shares: Shares);
    }
}
