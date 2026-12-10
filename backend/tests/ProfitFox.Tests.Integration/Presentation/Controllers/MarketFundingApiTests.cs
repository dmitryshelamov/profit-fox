using System.Net;
using System.Text.Json;

using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Tests.Integration.MarketData;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change redesign-pair-page, task 7.3: spec pair-funding-costs «Фандинг в ответе API», the predicted rate of the chart
///     (spec pair-indicators «Прогнозная ставка фандинга») and the open interest of the chart as candles («OI свечами»)
///     over the API with the fake market-data service, whose payments come every 8 hours from 2026-01-05.
/// </summary>
[NonParallelizable]
public sealed class MarketFundingApiTests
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
        await BenchServices.Get<IMarketPairRepository>().ReplaceAsync(
            [new MarketPair("SOLUSDT", 238.42m, null, null, null, 3_100_000_000m, 4_784_000m, null, 0.000184m, null, Now)],
            CancellationToken.None);
    }

    [TearDown]
    public async Task Stop()
    {
        await _market.DisposeAsync();
    }

    // Scenario «Ответ пары».
    [Test]
    public async Task The_funding_of_a_pair_has_the_rate_the_next_payment_and_four_periods()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/funding");

        Assert.That(answer.GetProperty("loading").GetBoolean(), Is.False);
        Assert.That(answer.GetProperty("rate").GetDouble(), Is.EqualTo(0.000184));
        // The payments are at 00:00, 08:00 and 16:00 UTC: the last at 08:00, the next at 16:00.
        Assert.That(answer.GetProperty("nextPayment").GetInt64(), Is.EqualTo(new DateTimeOffset(2026, 11, 30, 16, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds()));
        Assert.That(answer.GetProperty("stepHours").GetDouble(), Is.EqualTo(8));
        JsonElement[] periods = [.. answer.GetProperty("periods").EnumerateArray()];
        Assert.That(periods.Select(period => period.GetProperty("days").GetInt32()), Is.EqualTo(new[] { 1, 7, 30, 365 }));
        Assert.That(periods.Select(period => period.GetProperty("count").GetInt32()).Take(3), Is.EqualTo(new[] { 3, 21, 90 }));
        // A payment of 0.0006 every third one and 0.0001 the others: a day sums 0.0008.
        Assert.That(periods[0].GetProperty("sum").GetDouble(), Is.EqualTo(0.0008).Within(1e-12));
        Assert.That(periods[2].GetProperty("coveredDays").GetInt32(), Is.EqualTo(30));
        // The history of the fake starts on 2026-01-05: the year covers 329 days.
        Assert.That(periods[3].GetProperty("coveredDays").GetInt32(), Is.EqualTo(329));
        // Review of group 11: the tab counts the rate of a year; the answer has none.
        Assert.That(answer.TryGetProperty("annual", out _), Is.False);
    }

    // Spec «Таблица выплат» over the API.
    [Test]
    public async Task The_payments_of_a_pair_come_by_pages_of_fifty_the_newest_first()
    {
        await using BenchTestApplication api = Api();

        JsonElement first = await Answer(api, "/api/market/pairs/SOLUSDT/funding/payments?page=1");
        JsonElement second = await Answer(api, "/api/market/pairs/SOLUSDT/funding/payments?page=2");

        JsonElement[] items = [.. first.GetProperty("items").EnumerateArray()];
        Assert.That(items, Has.Length.EqualTo(50));
        Assert.That(items[0].GetProperty("time").GetInt64(), Is.EqualTo(new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds()));
        Assert.That(items.Select(item => item.GetProperty("time").GetInt64()), Is.Ordered.Descending);
        Assert.That((first.GetProperty("page").GetInt32(), first.GetProperty("pageSize").GetInt32(), first.GetProperty("hasMore").GetBoolean()), Is.EqualTo((1, 50, true)));
        Assert.That(second.GetProperty("items")[0].GetProperty("time").GetInt64(), Is.EqualTo(items[^1].GetProperty("time").GetInt64() - (long)TimeSpan.FromHours(8).TotalMilliseconds));
        // Change redesign-pair-page, task 11.3: «Колонки таблицы выплат». The payment of 08:00 is one of 0.0006 or 0.0001;
        // its rate of a year is by the step of 8 hours, its 7 days hold seven of 0.0006 and fourteen of 0.0001.
        double rate = items[0].GetProperty("rate").GetDouble();
        Assert.That(items[0].GetProperty("annual").GetDouble(), Is.EqualTo(rate * 8760 / 8).Within(1e-9));
        Assert.That(items[0].GetProperty("accumulated7d").GetDouble(), Is.EqualTo((7 * 0.0006) + (14 * 0.0001)).Within(1e-12));
        Assert.That(items[0].GetProperty("price").ValueKind, Is.EqualTo(JsonValueKind.Number));
    }

    // Change redesign-pair-page, task 11.3: «График выплат» — the payments of 30 days with the sum of their 7 days.
    [Test]
    public async Task The_funding_has_the_payments_of_30_days_with_the_sum_of_their_7_days()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/funding");

        JsonElement[] recent = [.. answer.GetProperty("recent").EnumerateArray()];
        Assert.That(recent, Has.Length.EqualTo(90));
        Assert.That(recent.Select(payment => payment.GetProperty("time").GetInt64()), Is.Ordered.Ascending);
        Assert.That(recent[^1].GetProperty("time").GetInt64(), Is.EqualTo(new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds()));
        Assert.That(recent.Select(payment => payment.GetProperty("accumulated7d").GetDouble()), Is.All.EqualTo((7 * 0.0006) + (14 * 0.0001)).Within(1e-12));
    }

    // Spec pair-indicators «Прогнозная ставка фандинга» over the API: the first page has the current candle too.
    [Test]
    public async Task The_rate_of_the_chart_is_the_last_point_of_every_candle()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/chart/funding-rate?timeframe=1h");

        Assert.That(answer.GetProperty("timeframe").GetString(), Is.EqualTo("1h"));
        JsonElement[] points = [.. answer.GetProperty("points").EnumerateArray()];
        Assert.That(points, Has.Length.EqualTo(501));
        Assert.That(points[^1].GetProperty("time").GetInt64(), Is.EqualTo(new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds()));
        Assert.That(points[^2].GetProperty("value").GetDouble(), Is.EqualTo(0.0001).Within(1e-12), "the point of :55");
        // Change redesign-pair-page, task 11.7: the candles the payments of every 8 hours fell in.
        long[] payments = [.. answer.GetProperty("payments").EnumerateArray().Select(payment => payment.GetInt64())];
        Assert.That(payments[^1], Is.EqualTo(new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds()));
        Assert.That(payments.Zip(payments.Skip(1), (earlier, later) => later - earlier), Is.All.EqualTo((long)TimeSpan.FromHours(8).TotalMilliseconds));
    }

    // Spec pair-indicators «OI свечами» over the API: the open, the high and the low by the close, which the line draws.
    [Test]
    public async Task The_open_interest_of_the_chart_has_the_open_the_high_and_the_low_of_every_candle()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "/api/market/pairs/SOLUSDT/chart/open-interest?timeframe=1h");

        JsonElement last = answer.GetProperty("openInterest")[answer.GetProperty("openInterest").GetArrayLength() - 1];
        Assert.That(new[] { "value", "open", "high", "low" }.Select(name => last.GetProperty(name).GetDouble()), Is.All.EqualTo(24_000d));
    }

    // Scenario «Пары нет».
    [Test]
    public async Task A_pair_outside_the_set_is_404()
    {
        await using BenchTestApplication api = Api();

        Assert.That((await api.Http.GetAsync("/api/market/pairs/NOSUCHUSDT/funding")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await api.Http.GetAsync("/api/market/pairs/NOSUCHUSDT/funding/payments?page=1")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await api.Http.GetAsync("/api/market/pairs/NOSUCHUSDT/chart/funding-rate?timeframe=1h")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    // Spec «Фандинг в ответе API»: a failure of the service is 502.
    [Test]
    public async Task A_failure_of_the_service_is_502()
    {
        await using BenchTestApplication api = Api();
        _market.Data.FundingRateFailure = true;

        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/chart/funding-rate?timeframe=1h")).StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
    }

    // Review of group 7: a failure of the payments is 502 for the funding and its pages too.
    [Test]
    public async Task A_failure_of_the_payments_is_502()
    {
        await using BenchTestApplication api = Api();
        _market.Data.FundingFailure = true;

        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/funding")).StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/funding/payments?page=1")).StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
    }

    // Design.md, decision 12: a share has an empty answer.
    [Test]
    public async Task A_share_has_an_empty_answer()
    {
        await using BenchTestApplication api = Api();

        JsonElement funding = await Answer(api, "/api/market/pairs/SBER/funding");
        JsonElement payments = await Answer(api, "/api/market/pairs/SBER/funding/payments?page=1");
        JsonElement chart = await Answer(api, "/api/market/pairs/SBER/chart/funding-rate?timeframe=1h");

        Assert.That(funding.GetProperty("periods").GetArrayLength(), Is.Zero);
        Assert.That(payments.GetProperty("items").GetArrayLength(), Is.Zero);
        Assert.That(chart.GetProperty("points").GetArrayLength(), Is.Zero);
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
