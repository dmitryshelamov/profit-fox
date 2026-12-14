using System.Net;
using System.Text.Json;

using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Services.MarketData;
using ProfitFox.Tests.Integration.MarketData;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change redesign-pair-page, task 5.5: spec pair-liquidations «Ликвидации в ответе API» over the API with the fake
///     market-data service, which keeps the minutes of liquidations of SOL.
/// </summary>
[NonParallelizable]
public sealed class MarketLiquidationsApiTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);
    private static readonly TInvestSettings Shares = new TInvestSettings(Enabled: true, HistoryStart: new DateTimeOffset(2024, 11, 1, 0, 0, 0, TimeSpan.Zero));
    private MarketDataServer _market = null!;

    // 12:02 in Moscow, 09:02 UTC.
    private static DateTimeOffset Now => Msk(Monday, 12, 2);

    [SetUp]
    public async Task Start()
    {
        await BenchDatabase.Reset();
        _market = await MarketDataServer.Start();
        _market.Data.Time = new FakeTimeProvider(Now);
        _market.Data.Schedule.AddRange(Weekdays(new DateOnly(2024, 11, 1), Monday.AddDays(7)).Select(day => new FakeScheduleDay(day)));
        _market.Data.Liquidations["sol"] =
        [
            new FakeLiquidation(Now.AddMinutes(-1), 70_000m, 0m, LongCount: 3, ShortCount: 0),
            new FakeLiquidation(Now.AddMinutes(-50), 0m, 20_000m, LongCount: 0, ShortCount: 2, Valid: false),
            new FakeLiquidation(Now.AddHours(-20), 2_400_000m, 100m, LongCount: 37, ShortCount: 1),
            new FakeLiquidation(Now.AddHours(-30), 9_000_000m, 0m)
        ];
    }

    [TearDown]
    public async Task Stop()
    {
        await _market.DisposeAsync();
    }

    // Scenario «Окна ликвидаций».
    [Test]
    public async Task The_liquidations_of_a_pair_are_ten_windows_with_longs_shorts_and_incomplete_minutes()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/liquidations");

        Assert.That(answer.GetProperty("loading").GetBoolean(), Is.False);
        JsonElement[] windows = [.. answer.GetProperty("windows").EnumerateArray()];
        Assert.That(windows.Select(window => window.GetProperty("minutes").GetInt32()), Is.EqualTo(new[] { 5, 15, 30, 60, 240, 480, 720, 960, 1200, 1440 }));
        Assert.That(windows.Select(window => window.GetProperty("longs").GetDouble()), Is.EqualTo(new[] { 70_000d, 70_000, 70_000, 70_000, 70_000, 70_000, 70_000, 70_000, 70_000, 2_470_000 }));
        Assert.That(windows.Select(window => window.GetProperty("shorts").GetDouble()), Is.EqualTo(new[] { 0d, 0, 0, 20_000, 20_000, 20_000, 20_000, 20_000, 20_000, 20_100 }));
        Assert.That(windows.Select(window => window.GetProperty("incomplete").GetBoolean()), Is.EqualTo(new[] { false, false, false, true, true, true, true, true, true, true }));
        JsonElement[] largest = [.. answer.GetProperty("largest").EnumerateArray()];
        Assert.That(largest, Has.Length.EqualTo(3), "the minute of 30 hours ago is out of the day");
        Assert.That(largest[0].GetProperty("time").GetInt64(), Is.EqualTo(Now.AddHours(-20).ToUnixTimeMilliseconds()));
        Assert.That(largest[0].GetProperty("longs").GetDouble(), Is.EqualTo(2_400_000d));
        Assert.That(largest[0].GetProperty("count").GetInt32(), Is.EqualTo(38));
        Assert.That(largest[2].GetProperty("incomplete").GetBoolean(), Is.True);
    }

    // Spec «Ликвидации по свечам» over the API: the first page has the current candle.
    [Test]
    public async Task The_liquidations_of_the_chart_are_the_sums_of_the_candles()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/chart/liquidations?timeframe=1h");

        Assert.That(answer.GetProperty("timeframe").GetString(), Is.EqualTo("1h"));
        JsonElement[] candles = [.. answer.GetProperty("candles").EnumerateArray()];
        var hour = new DateTimeOffset(Now.UtcTicks - (Now.UtcTicks % TimeSpan.TicksPerHour), TimeSpan.Zero);
        Assert.That(candles.Select(candle => candle.GetProperty("time").GetInt64()), Is.EqualTo(new[] { Now.AddHours(-30), Now.AddHours(-20), Now.AddMinutes(-50), Now.AddMinutes(-1) }.Select(time => new DateTimeOffset(time.UtcTicks - (time.UtcTicks % TimeSpan.TicksPerHour), TimeSpan.Zero).ToUnixTimeMilliseconds())));
        Assert.That(candles[^1].GetProperty("time").GetInt64(), Is.EqualTo(hour.ToUnixTimeMilliseconds()), "the current candle");
        Assert.That(candles[^1].GetProperty("longs").GetDouble(), Is.EqualTo(70_000d));
        Assert.That(candles[^2].GetProperty("incomplete").GetBoolean(), Is.True);
    }

    // Scenario «Пары нет».
    [Test]
    public async Task A_pair_outside_the_set_is_404()
    {
        await using BenchTestApplication api = Api();

        Assert.That((await api.Http.GetAsync("/api/market/pairs/NOSUCHUSDT/liquidations")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await api.Http.GetAsync("/api/market/pairs/NOSUCHUSDT/chart/liquidations?timeframe=1h")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    // Spec «Ликвидации в ответе API»: a failure of the service is 502.
    [Test]
    public async Task A_failure_of_the_service_is_502()
    {
        await using BenchTestApplication api = Api();
        _market.Data.LiquidationsFailure = true;

        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/liquidations")).StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/chart/liquidations?timeframe=1h")).StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
    }

    // Spec «Ликвидации в ответе API»: a share has an empty answer.
    [Test]
    public async Task A_share_has_an_empty_answer()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "/api/market/pairs/SBER/liquidations");
        JsonElement chart = await Answer(api, "/api/market/pairs/SBER/chart/liquidations?timeframe=1h");

        Assert.That((answer.GetProperty("windows").GetArrayLength(), answer.GetProperty("largest").GetArrayLength()), Is.EqualTo((0, 0)));
        Assert.That(chart.GetProperty("candles").GetArrayLength(), Is.Zero);
    }

    // As the other reads of the chart: a timeframe outside the five is refused with 422.
    [Test]
    public async Task A_timeframe_outside_the_five_is_422()
    {
        await using BenchTestApplication api = Api();

        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/chart/liquidations?timeframe=2h")).StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity));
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
