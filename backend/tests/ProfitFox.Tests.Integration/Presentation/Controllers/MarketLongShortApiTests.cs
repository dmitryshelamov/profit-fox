using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Services.MarketData;
using ProfitFox.Presentation.Contracts.Market;
using ProfitFox.Tests.Integration.MarketData;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change redesign-pair-page, task 6.4: spec pair-long-short «Доля лонгов в ответе API» and «Доля лонгов по свечам» over
///     the API with the fake market-data service, which keeps a point of 58.12 % longs every 5 minutes.
/// </summary>
[NonParallelizable]
public sealed class MarketLongShortApiTests
{
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);
    private static readonly TInvestSettings Shares = new TInvestSettings(Enabled: true, HistoryStart: new DateTimeOffset(2024, 11, 1, 0, 0, 0, TimeSpan.Zero));
    private MarketDataServer _market = null!;

    [SetUp]
    public async Task Start()
    {
        await BenchDatabase.Reset();
        _market = await MarketDataServer.Start();
        _market.Data.Time = new FakeTimeProvider(Msk(Monday, 12, 2));
        _market.Data.Schedule.AddRange(Weekdays(new DateOnly(2024, 11, 1), Monday.AddDays(7)).Select(day => new FakeScheduleDay(day)));
    }

    [TearDown]
    public async Task Stop()
    {
        await _market.DisposeAsync();
    }

    // Scenario «Ответ пары».
    [Test]
    public async Task The_ratio_of_a_pair_is_its_last_point_with_its_time_and_ten_windows_of_5_minutes_to_24_hours()
    {
        await using BenchTestApplication api = Api();

        PairLongShortResponse ratio = (await api.Http.GetFromJsonAsync<PairLongShortResponse>("/api/market/pairs/SOLUSDT/long-short", Json))!;

        Assert.That(ratio.Loading, Is.False);
        Assert.That(ratio.Last, Is.EqualTo(new LongShortPointResponse(Msk(Monday, 12).ToUnixTimeMilliseconds(), 0.5812, 0.4188)));
        Assert.That(ratio.Windows.Select(window => window.Minutes), Is.EqualTo(new[] { 5, 15, 30, 60, 240, 480, 720, 960, 1200, 1440 }));
        Assert.That(ratio.Windows.Select(window => window.Change), Is.All.EqualTo(0d), "the same share all day");
    }

    // Scenario «Акция».
    [Test]
    public async Task A_share_has_no_point_and_no_windows()
    {
        await using BenchTestApplication api = Api();

        HttpResponseMessage response = await api.Http.GetAsync("/api/market/pairs/SBER/long-short");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.That(answer.RootElement.TryGetProperty("last", out _), Is.False);
        Assert.That(answer.RootElement.GetProperty("windows").GetArrayLength(), Is.Zero);
        Assert.That(_market.Data.RestRequests, Has.None.StartsWith("long-short-ratio"));
    }

    [TestCase("/api/market/pairs/NOSUCHUSDT/long-short")]
    [TestCase("/api/market/pairs/NOSUCHUSDT/chart/long-short?timeframe=1h")]
    public async Task A_pair_outside_the_set_is_404(string path)
    {
        await using BenchTestApplication api = Api();

        Assert.That((await api.Http.GetAsync(path)).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    // Spec «Доля лонгов по свечам»: the ratio of every candle of the page, the last point inside it.
    [Test]
    public async Task The_page_of_the_chart_has_the_ratio_of_every_candle()
    {
        await using BenchTestApplication api = Api();

        PairChartLongShortResponse chart = (await api.Http.GetFromJsonAsync<PairChartLongShortResponse>("/api/market/pairs/SOLUSDT/chart/long-short?timeframe=1h", Json))!;

        Assert.That((chart.Symbol, chart.Timeframe, chart.Loading), Is.EqualTo(("SOLUSDT", "1h", false)));
        Assert.That(chart.Points, Has.Count.EqualTo(500));
        Assert.That(chart.Points[^1], Is.EqualTo(new ChartPoint(Msk(Monday, 11).ToUnixTimeMilliseconds(), 0.5812)));
    }

    [Test]
    public async Task A_timeframe_that_is_not_one_of_the_five_is_422()
    {
        await using BenchTestApplication api = Api();

        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/chart/long-short?timeframe=2h")).StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity));
    }

    // Spec «Доля лонгов в ответе API»: a failure of the service is 502.
    [Test]
    public async Task A_service_that_fails_is_502()
    {
        _market.Data.LongShortRestFailure = true;
        await using BenchTestApplication api = Api();

        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/long-short")).StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
    }

    private BenchTestApplication Api()
    {
        return new BenchTestApplication(_market, time: new FixedTime(Msk(Monday, 12, 2)), shares: Shares);
    }
}
