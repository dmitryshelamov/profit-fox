using System.Diagnostics;
using System.Globalization;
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
///     Change add-pair-order-book, task 4.3: spec pair-spot «Спред и глубина в ответе спота» over the API with the fake
///     market-data service, whose catalog has the spot pair of BTC (<c>spot-btc</c>) and none of SOL; the books of both markets
///     are read in a step of their own, kept 15 seconds, and never make the answer a failure.
/// </summary>
[NonParallelizable]
public sealed class MarketSpotBooksApiTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);
    private static readonly TInvestSettings Shares = new TInvestSettings(Enabled: true, HistoryStart: new DateTimeOffset(2024, 11, 1, 0, 0, 0, TimeSpan.Zero));
    private MarketDataServer _market = null!;

    private static DateTimeOffset Now => Msk(Monday, 12, 2);

    [SetUp]
    public async Task Start()
    {
        await BenchDatabase.Reset();
        _market = await MarketDataServer.Start();
        _market.Data.Time = new FakeTimeProvider(Now);
        _market.Data.Schedule.AddRange(Weekdays(new DateOnly(2024, 11, 1), Monday.AddDays(7)).Select(day => new FakeScheduleDay(day)));
        await BenchServices.Get<IMarketPairRepository>().ReplaceAsync([Snapshot("SOLUSDT"), Snapshot("BTCUSDT") with { Price = 100.25m }], CancellationToken.None);
        // Scenarios «Спред двух рынков» and «Глубина двух рынков»: the spot of BTC thin, the contract thick.
        _market.Data.OrderBooks["spot-btc"] = Book(100.24m, 100.26m, 0.000169m, 910_000m, 880_000m);
        _market.Data.OrderBooks["btc"] = Book(100.24m, 100.26m, 0.000042m, 11_500_000m, 21_400_000m);
        _market.Data.OrderBooks["sol"] = Book(238.41m, 238.43m, 0.000084m, 11_460_000m, 21_400_000m);
    }

    [TearDown]
    public async Task Stop()
    {
        _market.Data.OrderBookHang = false;
        await _market.DisposeAsync();
    }

    // Scenarios «Спред двух рынков» and «Глубина двух рынков» in the answer.
    [Test]
    public async Task The_answer_has_the_spread_and_the_depth_of_1_percent_of_the_spot_and_of_the_contract()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "BTCUSDT");

        Assert.That(answer.GetProperty("spotSpread").GetDouble(), Is.EqualTo(0.000169).Within(1e-12));
        Assert.That(answer.GetProperty("contractSpread").GetDouble(), Is.EqualTo(0.000042).Within(1e-12));
        Assert.That(answer.GetProperty("spotDepth").GetDouble(), Is.EqualTo(1_790_000d));
        Assert.That(answer.GetProperty("contractDepth").GetDouble(), Is.EqualTo(32_900_000d));
        Assert.That((answer.GetProperty("spotReach").ValueKind, answer.GetProperty("contractReach").ValueKind), Is.EqualTo((JsonValueKind.Null, JsonValueKind.Null)));
    }

    // Scenario «Книга контракта короче полосы» in the answer: the depth is null and the reach told.
    [Test]
    public async Task A_book_that_does_not_reach_1_percent_has_its_reach_in_place_of_its_depth()
    {
        _market.Data.OrderBooks["btc"] = Book(100.24m, 100.26m, 0.000042m, null, null, bidReach: 0.0021m, askReach: 0.0023m);
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "BTCUSDT");

        Assert.That(answer.GetProperty("contractDepth").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(answer.GetProperty("contractReach").GetDouble(), Is.EqualTo(0.0021));
        Assert.That(answer.GetProperty("spotDepth").GetDouble(), Is.EqualTo(1_790_000d));
    }

    // Scenario «Книги не ответили».
    [Test]
    public async Task Books_that_did_not_come_are_null_and_the_rest_of_the_answer_comes()
    {
        _market.Data.OrderBookFailure = 500;
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "BTCUSDT");

        Assert.That(answer.GetProperty("spotSymbol").GetString(), Is.EqualTo("BTCUSDT"));
        Assert.That(answer.GetProperty("spotTurnover").ValueKind, Is.EqualTo(JsonValueKind.Number));
        Assert.That(answer.GetProperty("periods").GetArrayLength(), Is.EqualTo(11));
        foreach (string name in new[] { "spotSpread", "spotDepth", "spotReach", "contractSpread", "contractDepth", "contractReach" })
        {
            Assert.That(answer.GetProperty(name).ValueKind, Is.EqualTo(JsonValueKind.Null), name);
        }
    }

    // Scenario «Книга спота не пришла» in the answer: Bybit did not give the book of the spot pair.
    [Test]
    public async Task A_book_of_the_spot_that_did_not_come_leaves_the_book_of_the_contract()
    {
        _market.Data.FailWhen = path => path.Contains("/spot-btc/order-book", StringComparison.Ordinal);
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "BTCUSDT");

        Assert.That((answer.GetProperty("spotSpread").ValueKind, answer.GetProperty("spotDepth").ValueKind), Is.EqualTo((JsonValueKind.Null, JsonValueKind.Null)));
        Assert.That(answer.GetProperty("contractSpread").GetDouble(), Is.EqualTo(0.000042).Within(1e-12));
    }

    // Scenario «У монеты нет спота».
    [Test]
    public async Task A_coin_without_a_spot_pair_has_the_book_of_the_contract_only()
    {
        await using BenchTestApplication api = Api();

        JsonElement answer = await Answer(api, "SOLUSDT");

        Assert.That((answer.GetProperty("spotSpread").ValueKind, answer.GetProperty("spotDepth").ValueKind), Is.EqualTo((JsonValueKind.Null, JsonValueKind.Null)));
        Assert.That(answer.GetProperty("contractSpread").GetDouble(), Is.EqualTo(0.000084).Within(1e-12));
        Assert.That(answer.GetProperty("contractDepth").GetDouble(), Is.EqualTo(32_860_000d));
    }

    // «Спред и глубина SHALL быть не старше 15 секунд»: the books are kept 15 seconds, while the rest of the answer is kept a
    // minute.
    [Test]
    public async Task The_books_are_read_again_after_15_seconds_while_the_rest_is_kept_a_minute()
    {
        var time = new FakeTimeProvider(Now);
        await using var api = new BenchTestApplication(_market, time: time, shares: Shares);
        await Answer(api, "BTCUSDT");
        int candles = Reads("candles");
        time.Advance(TimeSpan.FromSeconds(10));
        await Answer(api, "BTCUSDT");
        int kept = Reads("order-book");
        time.Advance(TimeSpan.FromSeconds(6));
        _market.Data.OrderBooks["btc"] = Book(100.24m, 100.26m, 0.0001m, 1m, 1m);

        JsonElement answer = await Answer(api, "BTCUSDT");

        Assert.That((kept, Reads("order-book")), Is.EqualTo((2, 4)), "two books, read once more after 16 seconds");
        Assert.That(answer.GetProperty("contractSpread").GetDouble(), Is.EqualTo(0.0001).Within(1e-12));
        Assert.That(Reads("candles"), Is.EqualTo(candles), "the rest of the answer is kept");
    }

    // «Чтение книг MUST NOT задерживать остальной ответ дольше его срока»: books that hang end with their step.
    [Test]
    public async Task Books_that_hang_end_with_their_step_and_the_answer_comes_within_15_seconds()
    {
        _market.Data.OrderBookHang = true;
        await using BenchTestApplication api = Api();

        var watch = Stopwatch.StartNew();
        JsonElement answer = await Answer(api, "BTCUSDT");

        Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(15)));
        Assert.That(answer.GetProperty("spotSymbol").GetString(), Is.EqualTo("BTCUSDT"));
        Assert.That((answer.GetProperty("spotSpread").ValueKind, answer.GetProperty("contractSpread").ValueKind), Is.EqualTo((JsonValueKind.Null, JsonValueKind.Null)));
    }

    // A book as the service writes it, its band of 1 % told and the others not.
    private static string Book(decimal bid, decimal ask, decimal spread, decimal? bidDepth, decimal? askDepth, decimal? bidReach = null, decimal? askReach = null)
    {
        static string Text(decimal? value)
        {
            return value?.ToString(CultureInfo.InvariantCulture) ?? "null";
        }

        return $$"""
            {
              "time": "{{Now.AddSeconds(-1).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss+00:00", CultureInfo.InvariantCulture)}}",
              "bid": {{Text(bid)}}, "ask": {{Text(ask)}}, "spread": {{Text(spread)}}, "buySlippage": null, "sellSlippage": null,
              "bidReach": {{Text(bidReach)}}, "askReach": {{Text(askReach)}},
              "bands": [ { "percent": 1, "bid": {{Text(bidDepth)}}, "ask": {{Text(askDepth)}} } ],
              "wallThreshold": null, "walls": []
            }
            """;
    }

    private int Reads(string what)
    {
        lock (_market.Data.RestRequests)
        {
            return _market.Data.RestRequests.Count(request => request.StartsWith(what, StringComparison.Ordinal) && !request.StartsWith($"{what}/", StringComparison.Ordinal));
        }
    }

    private static MarketPair Snapshot(string symbol)
    {
        return new MarketPair(symbol, 238.42m, 0.0062m, 0.0185m, 0.0437m, 3_100_000_000m, 4_784_000m, 4_784_000m * 238.42m, 0.000184m, null, DateTimeOffset.UtcNow);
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
        return new BenchTestApplication(_market, time: new FixedTime(Now), shares: Shares);
    }
}
