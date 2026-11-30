using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Presentation.Contracts.Preview;
using ProfitFox.Tests.Integration.MarketData;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Backtests;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change add-moex-shares, task 6.3: spec strategy-preview «Предпросмотр на акции» over the API and the fake market-data
///     service with the shares on — the preview of a strategy and of a signal on SBER by the rules of a run of shares.
/// </summary>
[NonParallelizable]
public sealed class SharePreviewTests
{
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

    private static readonly TInvestSettings Shares = new TInvestSettings(Enabled: true, HistoryStart: FakeMarketData.CoveredFrom);

    private static readonly TradingCalendar Calendar = new TradingCalendar(Weekdays(new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 1)));

    private MarketDataServer _market = null!;

    [SetUp]
    public async Task Start()
    {
        FakeMarketData.CoveredUntil = null;
        await BenchDatabase.Reset();
        _market = await MarketDataServer.Start();
        _market.Data.Schedule.AddRange(Calendar.Days.Select(day => new FakeScheduleDay(day)));
        // The close of a share is above 100 in the hours opened at an odd hour of UTC: 10:00, 12:00 … 18:00 of Moscow.
        _market.Data.CloseAt = (instrument, open) => instrument == "sber" ? (open.Hour % 2 == 1 ? "100.5" : "99.5") : null;
    }

    [TearDown]
    public async Task Stop()
    {
        await _market.DisposeAsync();
    }

    [Test]
    public async Task The_preview_of_a_strategy_on_SBER_has_the_candles_of_the_main_session_and_its_trades()
    {
        await using var api = new BenchTestApplication(_market, time: FixedTime.Exploration, shares: Shares);

        StrategyPreviewResponse preview = await Ok(await Strategy(api, "SBER", "1h", ShareStrategies.CloseLong));

        Assert.That(preview.Instrument, Is.EqualTo("SBER"));
        Assert.That(preview.Candles, Is.Not.Empty);
        Assert.That(preview.Candles.All(candle => Calendar.Contains(DateTimeOffset.FromUnixTimeMilliseconds(candle.OpenTime))), Is.True, "no candle of the morning or the evening");
        Assert.That(preview.Orders.Count(order => order.Outcome == "filled"), Is.GreaterThan(0));
        Assert.That(preview.Cycles.SelectMany(cycle => cycle.Fills).All(fill => Calendar.Contains(DateTimeOffset.FromUnixTimeMilliseconds(fill.Moment))), Is.True, "every fill in the main session");
    }

    [Test]
    public async Task An_order_on_the_candle_of_1h_closed_at_19_00_is_shown_with_the_refusal_session()
    {
        await using var api = new BenchTestApplication(_market, time: FixedTime.Exploration, shares: Shares);

        // A trade of 30 minutes leaves the position free at the close of 19:00.
        string short30 = ShareStrategies.CloseLong.Replace("\"after\": \"4h\"", "\"after\": \"30m\"", StringComparison.Ordinal);
        StrategyPreviewResponse preview = await Ok(await Strategy(api, "SBER", "1h", short30));

        PreviewOrder[] tails = [.. preview.Orders.Where(order => order.Outcome is "filled" or "excluded" && order.Reason != "period" && Calendar.EndsTrading(DateTimeOffset.FromUnixTimeMilliseconds(order.Moment)))];
        Assert.That(tails, Is.Not.Empty);
        Assert.That(tails.Select(order => (order.Outcome, order.Reason)).Distinct(), Is.EqualTo(new[] { ("excluded", (string?)"session") }));
    }

    [Test]
    public async Task The_preview_of_funding_short_on_SBER_is_refused_on_the_node_of_the_funding_rate()
    {
        await using var api = new BenchTestApplication(_market, time: FixedTime.Exploration, shares: Shares);

        HttpResponseMessage response = await Strategy(api, "SBER", "1h", BacktestGenerator.FundingShort);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), await response.Content.ReadAsStringAsync());
        JsonArray errors = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["errors"]!.AsArray();
        Assert.That(errors.Select(error => ((string?)error!["node"], (string)error["reason"]!)), Has.Some.Matches<(string?, string)>(error => error.Item1 == "rate" && error.Item2.Contains("фандинга нет", StringComparison.Ordinal)));
    }

    [Test]
    public async Task The_timeframe_1d_on_SBER_is_refused()
    {
        await using var api = new BenchTestApplication(_market, time: FixedTime.Exploration, shares: Shares);

        HttpResponseMessage response = await Strategy(api, "SBER", "1d", ShareStrategies.CloseLong);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("1d"));
    }

    [Test]
    public async Task With_the_shares_off_SBER_is_not_a_known_instrument()
    {
        await using var api = new BenchTestApplication(_market, time: FixedTime.Exploration);

        HttpResponseMessage response = await Strategy(api, "SBER", "1h", ShareStrategies.CloseLong);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(_market.Data.SharesCatalogReads, Is.Zero);
    }

    // Second round, finding 3: a catalog of shares that fails makes an unknown symbol unknown, not a 502.
    [Test]
    public async Task With_the_catalog_of_shares_failing_an_unknown_symbol_is_an_unknown_instrument()
    {
        _market.Data.SharesCatalogFailure = 503;
        await using var api = new BenchTestApplication(_market, time: FixedTime.Exploration, shares: Shares);

        HttpResponseMessage response = await Strategy(api, "NOSUCH", "1h", ShareStrategies.CloseLong);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("UnknownInstrument"));
    }

    private static Task<HttpResponseMessage> Strategy(BenchTestApplication api, string instrument, string timeframe, string graph)
    {
        return api.Http.PostAsJsonAsync("/api/preview/strategy", new JsonObject { ["instrument"] = instrument, ["timeframe"] = timeframe, ["strategy"] = JsonNode.Parse(graph) }, Json);
    }

    private static async Task<StrategyPreviewResponse> Ok(HttpResponseMessage response)
    {
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<StrategyPreviewResponse>(Json))!;
    }
}
