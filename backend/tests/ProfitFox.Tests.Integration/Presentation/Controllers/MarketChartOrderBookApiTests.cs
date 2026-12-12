using System.Diagnostics;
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
///     Change add-pair-order-book, task 5.1: the book of a page of the chart over the API (design.md, decision 4; spec
///     pair-indicators «Панели глубины и перевеса стакана», «Панели спреда и проскальзывания», «Панель стакана без
///     данных») with the fake market-data service keeping the minutes of the book of SOL.
/// </summary>
[NonParallelizable]
public sealed class MarketChartOrderBookApiTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);
    private static readonly TInvestSettings Shares = new TInvestSettings(Enabled: true, HistoryStart: new DateTimeOffset(2024, 11, 1, 0, 0, 0, TimeSpan.Zero));
    private MarketDataServer _market = null!;

    // 12:02 in Moscow, 09:02 UTC; the current hour opened at 09:00 UTC.
    private static DateTimeOffset Now => Msk(Monday, 12, 2);

    private static DateTimeOffset Hour => new DateTimeOffset(Now.UtcTicks - (Now.UtcTicks % TimeSpan.TicksPerHour), TimeSpan.Zero);

    [SetUp]
    public async Task Start()
    {
        await BenchDatabase.Reset();
        _market = await MarketDataServer.Start();
        _market.Data.Time = new FakeTimeProvider(Now);
        _market.Data.Schedule.AddRange(Weekdays(new DateOnly(2024, 11, 1), Monday.AddDays(7)).Select(day => new FakeScheduleDay(day)));
        // Two closed hours and the current one: 10:00 of two minutes, 11:00 of one, 12:00 (09:00 UTC) of two so far; 08:00
        // without minutes.
        _market.Data.BookMinutes["sol"] =
        [
            Minute(Hour.AddHours(-3), 60, 0.0002m, 11_000_000m, 21_000_000m),
            Minute(Hour.AddHours(-3).AddMinutes(30), 20, 0.0006m, 12_000_000m, 22_000_000m),
            Minute(Hour.AddHours(-1), 60, 0.000169m, 11_500_000m, 21_400_000m) with { BuySlippage = null, SellSlippage = 0.0003m },
            Minute(Hour, 60, 0.0001m, 10_000_000m, 20_000_000m),
            Minute(Hour.AddMinutes(1), 30, 0.0004m, 13_000_000m, 23_000_000m)
        ];
    }

    [TearDown]
    public async Task Stop()
    {
        _market.Data.Outage = FakeOutage.None;
        await _market.DisposeAsync();
    }

    // A row a candle from the minutes read with the interval of the timeframe; a candle without minutes has none; the first
    // page has the current candle from the minutes stored of it.
    [Test]
    public async Task The_first_page_has_a_row_a_candle_with_minutes_the_current_one_too()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/chart/order-book?timeframe=1h");

        Assert.That(answer.GetProperty("timeframe").GetString(), Is.EqualTo("1h"));
        JsonElement[] candles = [.. answer.GetProperty("candles").EnumerateArray()];
        Assert.That(candles.Select(candle => candle.GetProperty("time").GetInt64()), Is.EqualTo(new[] { Hour.AddHours(-3), Hour.AddHours(-1), Hour }.Select(time => time.ToUnixTimeMilliseconds())), "no row for the hour without minutes");
        Assert.That(candles[0].GetProperty("samples").GetInt32(), Is.EqualTo(80));
        Assert.That(candles[0].GetProperty("spread").GetDouble(), Is.EqualTo(((0.0002 * 60) + (0.0006 * 20)) / 80).Within(1e-12));
        JsonElement band = candles[1].GetProperty("bands").EnumerateArray().Single(item => item.GetProperty("percent").GetDouble() == 1);
        Assert.That((band.GetProperty("bid").GetDouble(), band.GetProperty("ask").GetDouble()), Is.EqualTo((11_500_000d, 21_400_000d)));
        Assert.That(candles[1].GetProperty("buySlippage").ValueKind, Is.EqualTo(JsonValueKind.Null), "a value in no sample stays empty");
        Assert.That(candles[1].GetProperty("bands").GetArrayLength(), Is.EqualTo(5));
        Assert.That(candles[2].GetProperty("spread").GetDouble(), Is.EqualTo(((0.0001 * 60) + (0.0004 * 30)) / 90).Within(1e-12), "the current candle from its minutes so far");
        string query = Queries().Single();
        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> asked = QueryHelpers.ParseQuery(query[query.IndexOf('?')..]);
        Assert.That(asked["interval"].ToString(), Is.EqualTo("1h"));
        Assert.That((Moment(asked["from"]!), Moment(asked["to"]!)), Is.EqualTo((Hour.AddHours(-500), Hour.AddHours(1))));
    }

    // Pages by before: the page of the chart with the same end, without the current candle.
    [Test]
    public async Task An_earlier_page_is_the_window_of_500_candles_before_its_end()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, $"/api/market/pairs/SOLUSDT/chart/order-book?timeframe=1h&before={Hour.ToUnixTimeMilliseconds()}");

        Assert.That(answer.GetProperty("candles").EnumerateArray().Select(candle => candle.GetProperty("time").GetInt64()), Is.EqualTo(new[] { Hour.AddHours(-3), Hour.AddHours(-1) }.Select(time => time.ToUnixTimeMilliseconds())));
        string query = Queries().Single();
        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> asked = QueryHelpers.ParseQuery(query[query.IndexOf('?')..]);
        Assert.That((Moment(asked["from"]!), Moment(asked["to"]!)), Is.EqualTo((Hour.AddHours(-500), Hour)));
    }

    // Owner's decision 2026-12-12 («Да, держать минуту»): the first page of 1d sums the minutes since the start of the
    // collection of the book, so it is kept a minute — a second request inside it does not read the service, one after does.
    [Test]
    public async Task The_first_page_of_1d_is_kept_a_minute()
    {
        var time = new FakeTimeProvider(Now);
        await using var api = new BenchTestApplication(_market, time: time, shares: Shares);
        await Answer(api, "/api/market/pairs/SOLUSDT/chart/order-book?timeframe=1d");

        time.Advance(TimeSpan.FromSeconds(50));
        await Answer(api, "/api/market/pairs/SOLUSDT/chart/order-book?timeframe=1d");
        Assert.That(Queries(), Has.Count.EqualTo(1), "inside the minute the answer kept");

        time.Advance(TimeSpan.FromSeconds(11));
        await Answer(api, "/api/market/pairs/SOLUSDT/chart/order-book?timeframe=1d");
        Assert.That(Queries(), Has.Count.EqualTo(2), "after the minute the service read again");
    }

    // The other timeframes, and the earlier pages of 1d, are kept as the panels of piece 1: 10 seconds.
    [TestCase("timeframe=1h")]
    [TestCase("timeframe=4h")]
    [TestCase("timeframe=1d&before=1795996800000")]
    public async Task Another_first_page_and_an_earlier_page_of_1d_are_read_again_after_10_seconds(string query)
    {
        var time = new FakeTimeProvider(Now);
        await using var api = new BenchTestApplication(_market, time: time, shares: Shares);
        await Answer(api, $"/api/market/pairs/SOLUSDT/chart/order-book?{query}");

        time.Advance(TimeSpan.FromSeconds(11));
        await Answer(api, $"/api/market/pairs/SOLUSDT/chart/order-book?{query}");

        Assert.That(Queries(), Has.Count.EqualTo(2));
    }

    [Test]
    public async Task A_share_has_no_rows_and_an_unknown_pair_is_404_and_a_timeframe_outside_the_five_is_422()
    {
        await using BenchTestApplication api = Api();

        JsonElement share = await Answer(api, "/api/market/pairs/SBER/chart/order-book?timeframe=1h");

        Assert.That(share.GetProperty("candles").GetArrayLength(), Is.Zero);
        Assert.That((await api.Http.GetAsync("/api/market/pairs/NOSUCHUSDT/chart/order-book?timeframe=1h")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/chart/order-book?timeframe=2h")).StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity));
        Assert.That(Queries(), Is.Empty);
    }

    // Scenario «Чтение не удалось»: a failure is 502, which the panel tells with «Повторить».
    [Test]
    public async Task A_failure_of_the_service_is_502()
    {
        _market.Data.OrderBookFailure = 500;
        await using BenchTestApplication api = Api();

        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/chart/order-book?timeframe=1h")).StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
    }

    // Spec pair-page-layout «Общий срок запроса страницы пары»: a silent service is 502 within 14 seconds.
    [Test]
    public async Task A_silent_service_is_502_within_15_seconds()
    {
        await _market.DisposeAsync();
        _market = await MarketDataServer.Start(sockets: true);
        await using var api = new BenchTestApplication(_market);
        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        _market.Data.OutageAfterCatalog = true;
        _market.Data.Outage = FakeOutage.Hang;

        var watch = Stopwatch.StartNew();
        HttpResponseMessage response = await api.Http.GetAsync("/api/market/pairs/SOLUSDT/chart/order-book?timeframe=1h");

        Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(15)));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
    }

    private static FakeBookMinute Minute(DateTimeOffset time, int samples, decimal spread, decimal bid, decimal ask)
    {
        return new FakeBookMinute(time, samples, spread, 0.0001m, 0.0001m, Bands: new Dictionary<decimal, (decimal?, decimal?)> { [0.5m] = (bid / 2, ask / 2), [1m] = (bid, ask), [5m] = (bid * 3, ask * 3) });
    }

    private List<string> Queries()
    {
        lock (_market.Data.RestRequests)
        {
            return [.. _market.Data.RestQueries.Where(query => query.Contains("/order-book/minutes", StringComparison.Ordinal))];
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
