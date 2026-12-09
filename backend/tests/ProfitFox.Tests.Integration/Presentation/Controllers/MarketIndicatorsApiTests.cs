using System.Net;
using System.Text.Json;

using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Services.MarketData;
using ProfitFox.Tests.Integration.MarketData;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change redesign-pair-page, task 8.3: spec pair-summary «Обновление и ответ «Индикаторов сейчас»» over the API with the
///     fake market-data service, whose prices of <c>SOLUSDT</c> swing wider the further back they are — so that the highs and
///     the lows of 24 hours, 7 and 30 days are six prices —, and whose <c>BTCUSDT</c> swings on its own.
/// </summary>
[NonParallelizable]
public sealed class MarketIndicatorsApiTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);
    private static readonly TInvestSettings Shares = new TInvestSettings(Enabled: true, HistoryStart: new DateTimeOffset(2024, 11, 1, 0, 0, 0, TimeSpan.Zero));
    private MarketDataServer _market = null!;

    [SetUp]
    public async Task Start()
    {
        await BenchDatabase.Reset();
        _market = await MarketDataServer.Start();
        DateTimeOffset now = Msk(Monday, 12, 2);
        _market.Data.Time = new FakeTimeProvider(now);
        _market.Data.Schedule.AddRange(Weekdays(new DateOnly(2024, 11, 1), Monday.AddDays(7)).Select(day => new FakeScheduleDay(day)));
        _market.Data.PricesAt = (instrument, open, step) =>
        {
            double age = (now - open).TotalHours;
            double swing = instrument == "btc" ? 300 * Math.Sin(age / 7) : (1 + (age / 24)) * Math.Sin(age / 5);
            decimal close = Math.Round((decimal)((instrument == "btc" ? 50_000 : 200) + swing), 2);
            return (close + 0.5m, close - 0.5m, close);
        };
    }

    [TearDown]
    public async Task Stop()
    {
        await _market.DisposeAsync();
    }

    // Scenario «Ответ пары»: six levels, four RSI, two averages with their order, the rows against BTC, the volatility and
    // the place of the open interest.
    [Test]
    public async Task The_answer_of_a_pair_has_six_levels_four_rsi_two_averages_the_rows_against_btc_the_volatility_and_the_place_of_oi()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "SOLUSDT");

        Assert.That(answer.GetProperty("loading").GetBoolean(), Is.False);
        Assert.That(answer.GetProperty("levels").GetArrayLength(), Is.EqualTo(6));
        Assert.That(answer.GetProperty("levels").EnumerateArray().Select(level => level.GetProperty("price").GetDouble()), Is.Ordered.Descending);
        Assert.That(answer.GetProperty("rsi").EnumerateArray().Select(rsi => rsi.GetProperty("timeframe").GetString()), Is.EqualTo(new[] { "1h", "4h", "1d", "1w" }));
        Assert.That(answer.GetProperty("rsi").EnumerateArray().Select(rsi => rsi.GetProperty("value").ValueKind), Has.All.EqualTo(JsonValueKind.Number));
        Assert.That(answer.GetProperty("sma50").GetProperty("distance").ValueKind, Is.EqualTo(JsonValueKind.Number));
        Assert.That(answer.GetProperty("sma200").GetProperty("distance").ValueKind, Is.EqualTo(JsonValueKind.Number));
        Assert.That(answer.GetProperty("order").GetString(), Is.AnyOf("rising", "falling", "mixed"));
        JsonElement btc = answer.GetProperty("againstBtc");
        Assert.That(new[] { "change7d", "change30d", "correlation", "beta" }.Select(name => btc.GetProperty(name).ValueKind), Has.All.EqualTo(JsonValueKind.Number));
        Assert.That(answer.GetProperty("volatility").ValueKind, Is.EqualTo(JsonValueKind.Number));
        Assert.That(answer.GetProperty("interestPlace").ValueKind, Is.EqualTo(JsonValueKind.Number));
        // Change redesign-pair-page, task 11.11: the place of the daily RSI and the volatility of BTCUSDT.
        Assert.That(answer.GetProperty("rsiPlace").GetProperty("share").ValueKind, Is.EqualTo(JsonValueKind.Number));
        Assert.That(answer.GetProperty("rsiPlace").GetProperty("days").GetInt32(), Is.InRange(30, 365));
        Assert.That(answer.GetProperty("btcVolatility").ValueKind, Is.EqualTo(JsonValueKind.Number));
    }

    // Scenario «Ответ акции»: levels, RSI, averages and volatility, and no rows against BTC and no place of OI.
    [Test]
    public async Task The_answer_of_a_share_has_no_rows_against_btc_and_no_place_of_oi()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "SBER");

        Assert.That(answer.GetProperty("loading").GetBoolean(), Is.False);
        Assert.That(answer.GetProperty("levels").GetArrayLength(), Is.GreaterThan(0));
        Assert.That(answer.GetProperty("rsi").GetArrayLength(), Is.EqualTo(4));
        Assert.That(answer.GetProperty("volatility").ValueKind, Is.EqualTo(JsonValueKind.Number));
        Assert.That(answer.GetProperty("againstBtc").ValueKind, Is.EqualTo(JsonValueKind.Null), "an empty value comes as null");
        Assert.That(answer.GetProperty("interestPlace").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(_market.Data.InterestRequests, Has.None.Matches<object>(request => request.ToString()!.Contains("sber", StringComparison.Ordinal)));
        Assert.That(_market.Data.RestRequests, Has.None.StartsWith("open-interest sber"));
    }

    // Scenario «Страница BTC».
    [Test]
    public async Task The_answer_of_btc_has_no_rows_against_itself_and_has_its_volatility()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "BTCUSDT");

        Assert.That(answer.GetProperty("againstBtc").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(answer.GetProperty("volatility").ValueKind, Is.EqualTo(JsonValueKind.Number));
    }

    [Test]
    public async Task A_pair_outside_the_set_is_404()
    {
        await using BenchTestApplication api = Api();

        Assert.That((await api.Http.GetAsync("/api/market/pairs/NOSUCHUSDT/indicators")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    // While the service loads the candles of the pair the answer says so and has nothing else.
    [Test]
    public async Task While_the_service_loads_the_candles_the_answer_is_loading()
    {
        _market.Data.Loading.Add("sol");
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "SOLUSDT");

        Assert.That(answer.GetProperty("loading").GetBoolean(), Is.True);
        Assert.That(answer.GetProperty("levels").GetArrayLength(), Is.Zero);
        Assert.That(answer.GetProperty("price").ValueKind, Is.EqualTo(JsonValueKind.Null));
    }

    private static async Task<JsonElement> Answer(BenchTestApplication api, string symbol)
    {
        HttpResponseMessage response = await api.Http.GetAsync($"/api/market/pairs/{symbol}/indicators");
        string body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        using var answer = JsonDocument.Parse(body);
        return answer.RootElement.Clone();
    }

    private BenchTestApplication Api()
    {
        return new BenchTestApplication(_market, time: new FixedTime(Msk(Monday, 12, 2)), shares: Shares);
    }
}
