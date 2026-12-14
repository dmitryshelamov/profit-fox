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
///     Change redesign-pair-page, task 9.4: spec pair-spot «Спот в ответе API» over the API with the fake market-data
///     service, whose catalog has the spot pair and the USDC perpetual of BTC and nothing of the kind for SOL.
/// </summary>
[NonParallelizable]
public sealed class MarketSpotApiTests
{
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
        await BenchServices.Get<IMarketPairRepository>().ReplaceAsync([Snapshot("SOLUSDT"), Snapshot("BTCUSDT") with { Price = 100.25m }], CancellationToken.None);
    }

    [TearDown]
    public async Task Stop()
    {
        await _market.DisposeAsync();
    }

    // Scenario «Ответ без спота».
    [Test]
    public async Task A_pair_without_a_spot_pair_has_no_spot_and_has_the_open_interest_of_its_coin()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "SOLUSDT");

        Assert.That(answer.GetProperty("spotSymbol").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(answer.GetProperty("coin").GetString(), Is.EqualTo("SOL"));
        Assert.That(answer.GetProperty("basis").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(answer.GetProperty("spotTurnover").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(answer.GetProperty("periods").EnumerateArray().Select(period => period.GetProperty("spotNetBuys").ValueKind), Has.All.EqualTo(JsonValueKind.Null));
        Assert.That(answer.GetProperty("contractTurnover").GetDouble(), Is.EqualTo(3.1e9));
        JsonElement interest = answer.GetProperty("interest");
        Assert.That(interest.GetArrayLength(), Is.EqualTo(1));
        Assert.That(interest[0].GetProperty("symbol").GetString(), Is.EqualTo("SOLUSDT"));
        Assert.That(interest[0].GetProperty("coins").GetDouble(), Is.EqualTo(4_784_000d));
    }

    // Scenario «Спот есть» over the API: the spot pair, its turnover and the two contracts of the coin.
    [Test]
    public async Task A_pair_with_a_spot_pair_has_its_symbol_its_turnover_and_the_two_contracts_of_its_coin()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "BTCUSDT");

        Assert.That(answer.GetProperty("spotSymbol").GetString(), Is.EqualTo("BTCUSDT"));
        Assert.That(answer.GetProperty("coin").GetString(), Is.EqualTo("BTC"));
        // Review of group 9: the fake gives 288 candles of 5 minutes of 62.5 coins at 100.25, 48 % of them bought.
        Assert.That(answer.GetProperty("spotTurnover").GetDouble(), Is.EqualTo(288 * 62.5 * 100.25).Within(1e-6));
        JsonElement[] periods = [.. answer.GetProperty("periods").EnumerateArray()];
        // Change redesign-pair-page, task 11.17: eleven periods, both markets from their candles — the fake gives the contract
        // the same candles, 48 % of them bought —, with their changes to the period before.
        Assert.That(periods.Select(period => period.GetProperty("minutes").GetInt32()), Is.EqualTo(new[] { 5, 15, 60, 240, 720, 1440, 4320, 10080, 43200, 129600, 525600 }));
        JsonElement[] fiveMinutes = periods[3..6];
        Assert.That(fiveMinutes.Select(period => period.GetProperty("spotNetBuys").GetDouble()), Is.EqualTo(new[] { -0.04 * 48 * 62.5 * 100.25, -0.04 * 144 * 62.5 * 100.25, -0.04 * 288 * 62.5 * 100.25 }).Within(1e-6));
        Assert.That(fiveMinutes.Select(period => period.GetProperty("contractNetBuys").GetDouble()), Is.EqualTo(new[] { -0.04 * 48 * 62.5 * 100.25, -0.04 * 144 * 62.5 * 100.25, -0.04 * 288 * 62.5 * 100.25 }).Within(1e-6));
        Assert.That(fiveMinutes.Select(period => period.GetProperty("spotChange").GetDouble()), Has.All.EqualTo(0d).Within(1e-9));
        Assert.That(fiveMinutes.Select(period => period.GetProperty("leader").GetString()), Has.All.EqualTo("bothSell"));
        Assert.That(answer.GetProperty("basis").GetDouble(), Is.EqualTo(0d), "both markets close at 100.25");
        Assert.That(answer.GetProperty("interest").EnumerateArray().Select(contract => contract.GetProperty("symbol").GetString()), Is.EqualTo(new[] { "BTCUSDT", "BTCPERP" }));
    }

    // Change redesign-pair-page, group 12: candles of 5 minutes whose buys are known for 95 % of their volume and that have no
    // buy volume of their own give the net buys of that part — before v24 the periods were empty.
    [Test]
    public async Task Candles_with_95_percent_of_their_buys_known_give_the_net_buys_of_that_part()
    {
        _market.Data.SidedShare = 0.95m;
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "BTCUSDT");

        JsonElement[] fiveMinutes = [.. answer.GetProperty("periods").EnumerateArray().Skip(3).Take(3)];
        double[] expected = [-0.04 * 0.95 * 48 * 62.5 * 100.25, -0.04 * 0.95 * 144 * 62.5 * 100.25, -0.04 * 0.95 * 288 * 62.5 * 100.25];
        Assert.That(fiveMinutes.Select(period => period.GetProperty("spotNetBuys").ValueKind), Has.All.EqualTo(JsonValueKind.Number));
        Assert.That(fiveMinutes.Select(period => period.GetProperty("spotNetBuys").GetDouble()), Is.EqualTo(expected).Within(1e-6));
        Assert.That(fiveMinutes.Select(period => period.GetProperty("contractNetBuys").GetDouble()), Is.EqualTo(expected).Within(1e-6));
    }

    // Task 9.6: the turnover of the contract of the tab is that of the header.
    [Test]
    public async Task The_turnover_of_the_contract_of_the_tab_is_that_of_the_header()
    {
        await using BenchTestApplication api = Api();

        JsonElement spot = await Answer(api, "SOLUSDT");
        HttpResponseMessage response = await api.Http.GetAsync("/api/market/pairs/SOLUSDT");
        using var header = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.That(spot.GetProperty("contractTurnover").GetDouble(), Is.EqualTo(header.RootElement.GetProperty("turnover24h").GetDouble()));
    }

    // Scenario «Пары нет».
    [Test]
    public async Task A_pair_outside_the_set_is_404()
    {
        await using BenchTestApplication api = Api();

        Assert.That((await api.Http.GetAsync("/api/market/pairs/NOSUCHUSDT/spot")).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    // Spec «Спот в ответе API»: a failure of the service is 502.
    [Test]
    public async Task A_catalog_that_fails_is_502()
    {
        await using BenchTestApplication api = Api();
        // The set of pairs is read by another request and kept a minute; the catalog of the spot is read on its own.
        Assert.That((await api.Http.GetAsync("/api/market/pairs/SOLUSDT/long-short")).StatusCode, Is.EqualTo(HttpStatusCode.OK), "the set of pairs is read");
        _market.Data.Catalog = "not json";

        Assert.That((await api.Http.GetAsync("/api/market/pairs/BTCUSDT/spot")).StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
    }

    // Design.md, decision 12: a share has an empty answer.
    [Test]
    public async Task A_share_has_an_empty_answer()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "SBER");

        Assert.That(answer.GetProperty("spotSymbol").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(answer.GetProperty("interest").GetArrayLength(), Is.Zero);
    }

    private static MarketPair Snapshot(string symbol)
    {
        PairWindow Window(int minutes) => new PairWindow(minutes, 0.01m, 180_000_000m, null, 0.5m, null, null) { NetBuys = 5_000_000m };
        return new MarketPair(symbol, 238.42m, 0.0062m, 0.0185m, 0.0437m, 3_100_000_000m, 4_784_000m, 4_784_000m * 238.42m, 0.000184m, null, DateTimeOffset.UnixEpoch)
        {
            Windows = [Window(60), Window(240), Window(1440)]
        };
    }

    private static async Task<JsonElement> Answer(BenchTestApplication api, string symbol)
    {
        HttpResponseMessage response = await api.Http.GetAsync($"/api/market/pairs/{symbol}/spot");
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
