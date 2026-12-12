using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Services.MarketData;
using ProfitFox.Tests.Integration.MarketData;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change add-pair-order-book, task 7.1: the map of the book of a page of the chart over the API (design.md, decision 8;
///     spec pair-indicators «Карта стакана на графике») with the fake market-data service keeping the columns of SOL.
/// </summary>
[NonParallelizable]
public sealed class MarketChartBookMapApiTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);
    private static readonly TInvestSettings Shares = new TInvestSettings(Enabled: true, HistoryStart: new DateTimeOffset(2024, 11, 1, 0, 0, 0, TimeSpan.Zero));
    private MarketDataServer _market = null!;

    private static DateTimeOffset Now => Msk(Monday, 15, 2);

    private static DateTimeOffset Hour => new DateTimeOffset(Now.UtcTicks - (Now.UtcTicks % TimeSpan.TicksPerHour), TimeSpan.Zero);

    [SetUp]
    public async Task Start()
    {
        await BenchDatabase.Reset();
        _market = await MarketDataServer.Start();
        _market.Data.Time = new FakeTimeProvider(Now);
        _market.Data.Schedule.AddRange(Weekdays(new DateOnly(2024, 11, 1), Monday.AddDays(7)).Select(day => new FakeScheduleDay(day)));
        // A column an hour for the 500 closed hours and the current one, which the service does not give.
        _market.Data.MapColumns["sol"] = [.. Enumerable.Range(0, 501).Select(index => Column(Hour.AddHours(-500 + index), "1h", index))];
    }

    [TearDown]
    public async Task Stop()
    {
        await _market.DisposeAsync();
    }

    // A column a closed candle, read from the service in pieces of 200 columns; the current candle has none.
    [Test]
    public async Task The_first_page_has_a_column_a_closed_candle_read_in_three_pieces()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/chart/book-map?timeframe=1h");

        Assert.That(answer.GetProperty("step").GetDouble(), Is.EqualTo(0.001));
        Assert.That(answer.GetProperty("keptDays").GetInt32(), Is.EqualTo(90));
        JsonElement[] columns = [.. answer.GetProperty("columns").EnumerateArray()];
        Assert.That(columns, Has.Length.EqualTo(500));
        Assert.That(columns[^1].GetProperty("time").GetInt64(), Is.EqualTo(Hour.AddHours(-1).ToUnixTimeMilliseconds()), "the current candle has no column");
        Assert.That((columns[0].GetProperty("bidFrom").GetInt32(), columns[0].GetProperty("askFrom").GetInt32()), Is.EqualTo((5470, 5480)));
        Assert.That(columns[0].GetProperty("bids").EnumerateArray().Select(value => value.GetInt64()), Is.EqualTo(new long[] { 100, 200, 0 }));
        List<string> queries = Queries();
        Assert.That(queries, Has.Count.EqualTo(3));
        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> first = QueryHelpers.ParseQuery(queries[0][queries[0].IndexOf('?')..]);
        Assert.That((first["interval"].ToString(), Moment(first["from"]!), Moment(first["to"]!)), Is.EqualTo(("1h", Hour.AddHours(-500), Hour)));
    }

    // Scenario «Глубже срока»: a window older than what the service keeps is an empty answer without a request.
    [Test]
    public async Task A_window_older_than_the_columns_are_kept_is_empty_without_a_request()
    {
        await using BenchTestApplication api = Api();
        DateTimeOffset end = Hour.AddDays(-12);

        JsonElement answer = await Answer(api, $"/api/market/pairs/SOLUSDT/chart/book-map?timeframe=5m&before={end.ToUnixTimeMilliseconds()}");

        Assert.That(answer.GetProperty("columns").GetArrayLength(), Is.Zero);
        Assert.That(answer.GetProperty("keptDays").GetInt32(), Is.EqualTo(10));
        Assert.That(Queries(), Is.Empty);
    }

    // A window that reaches past what the service keeps is asked from where the columns are kept.
    [Test]
    public async Task A_window_reaching_past_what_is_kept_is_asked_from_where_it_is_kept()
    {
        await using BenchTestApplication api = Api();
        DateTimeOffset end = Hour.AddDays(-80);

        await Answer(api, $"/api/market/pairs/SOLUSDT/chart/book-map?timeframe=1h&before={end.ToUnixTimeMilliseconds()}");

        string query = Queries().First();
        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> asked = QueryHelpers.ParseQuery(query[query.IndexOf('?')..]);
        Assert.That((Moment(asked["from"]!), Moment(asked["to"]!)), Is.EqualTo((Hour.AddDays(-90), end)));
    }

    // Design.md, decision 8: the answer of a page is compressed.
    [Test]
    public async Task The_answer_is_compressed()
    {
        await using BenchTestApplication api = Api();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/market/pairs/SOLUSDT/chart/book-map?timeframe=1h");
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));

        HttpResponseMessage response = await api.Http.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.Content.Headers.ContentEncoding, Does.Contain("gzip"));
    }

    [Test]
    public async Task A_share_has_no_columns_an_unknown_pair_is_404_a_timeframe_outside_the_five_422_and_a_failure_502()
    {
        await using BenchTestApplication api = Api();

        Assert.That((await Answer(api, "/api/market/pairs/SBER/chart/book-map?timeframe=1h")).GetProperty("columns").GetArrayLength(), Is.Zero);
        Assert.That((await api.Http.GetAsync("/api/market/pairs/NOSUCHUSDT/chart/book-map?timeframe=1h")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/chart/book-map?timeframe=2h")).StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity));
        _market.Data.OrderBookFailure = 500;
        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/chart/book-map?timeframe=1h")).StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
    }

    private static FakeMapColumn Column(DateTimeOffset time, string interval, int index)
    {
        return new FakeMapColumn(time, interval, 5470 + index, [100, 200, 0], 5480 + index, [300, 50]);
    }

    private List<string> Queries()
    {
        lock (_market.Data.RestRequests)
        {
            return [.. _market.Data.RestQueries.Where(query => query.Contains("/order-book/map", StringComparison.Ordinal))];
        }
    }

    private static DateTimeOffset Moment(string text)
    {
        return DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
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
