using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Presentation.Contracts.Market;
using ProfitFox.Tests.Integration.MarketData;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change add-pair-window-stats, task 3.1: spec pair-windows «Окна в ответе пары» over the API — the page of a pair carries
///     its seven windows with the share of buys, the rows of the list carry none, and a share has no open interest and no
///     funding in its windows.
/// </summary>
[NonParallelizable]
public sealed class MarketPairWindowsApiTests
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
        _market.Data.Schedule.AddRange(Weekdays(new DateOnly(2024, 11, 1), Monday.AddDays(7)).Select(day => new FakeScheduleDay(day)));
        await BenchServices.Get<IMarketPairRepository>().ReplaceAsync(
            [
                Pair("SOLUSDT") with { Windows = Windows() },
                Pair("BTCUSDT"),
                Share("SBER") with
                {
                    Windows = [.. Windows().Select(window => window with { OpenInterestChange = 0.01m, FundingSum = 0.0001m })]
                }
            ],
            CancellationToken.None);
    }

    [TearDown]
    public async Task Stop()
    {
        await _market.DisposeAsync();
    }

    /// <summary>
    ///     «Окна пары» (change redesign-pair-page, task 4.6): ten windows of 5 minutes to 24 hours in order with their length in
    ///     minutes, their net buys and their status, an empty value null; the share of buys as the book counted it (task 7.2).
    /// </summary>
    [Test]
    public async Task The_page_of_a_pair_carries_its_ten_windows()
    {
        await using BenchTestApplication api = Api();

        MarketPairResponse sol = await Page(api, "SOLUSDT");

        Assert.That(sol.Windows!.Select(window => window.Minutes), Is.EqualTo(new[] { 5, 15, 30, 60, 240, 480, 720, 960, 1200, 1440 }));
        Assert.That(sol.Windows![3], Is.EqualTo(new PairWindowResponse(60, 0.0062, 180_000_000, 756_000, 0.58, 28_800_000, 0.004, 0, "longsOpening")));
        Assert.That(sol.Windows![4].BuyShare, Is.EqualTo(0.55).Within(1e-12), "1 441 000 of 2 620 000");
        Assert.That(sol.Windows![5].BuyShare, Is.Null, "too little of the buy volume is known");
        Assert.That(sol.Windows![5].NetBuys, Is.Null, "empty with the share of buys");
        Assert.That(sol.Windows![6].BuyShare, Is.Null, "a volume of 0");
        Assert.That(sol.Windows!.Take(3).Select(window => window.Status), Is.EqualTo(new[] { null, "shortsOpening", "shortsClosing" }));
        Assert.That(sol.Windows![8].Status, Is.EqualTo("longsClosing"));
        Assert.That(sol.Windows![9], Is.EqualTo(new PairWindowResponse(1440, null, null, null, null, null, null, null, null)));
    }

    [Test]
    public async Task A_pair_whose_snapshot_has_no_windows_yet_has_none_in_its_page()
    {
        await using BenchTestApplication api = Api();

        Assert.That((await Page(api, "BTCUSDT")).Windows, Is.Null);
        Assert.That((await Page(api, "ETHUSDT")).Windows, Is.Null, "a pair without a snapshot");
    }

    /// <summary>
    ///     «Список без окон»: the rows of the list of the market carry no windows.
    /// </summary>
    [Test]
    public async Task The_rows_of_the_list_carry_no_windows()
    {
        await using BenchTestApplication api = Api();

        HttpResponseMessage response = await api.Http.GetAsync("/api/market/pairs");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        using var page = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        JsonElement[] items = [.. page.RootElement.GetProperty("items").EnumerateArray()];
        Assert.That(items.Select(item => item.GetProperty("symbol").GetString()), Is.EquivalentTo(new[] { "SOLUSDT", "BTCUSDT", "SBER" }));
        Assert.That(items.Select(item => item.TryGetProperty("windows", out JsonElement windows) ? windows.ValueKind : JsonValueKind.Undefined), Has.None.EqualTo(JsonValueKind.Array));
    }

    /// <summary>
    ///     Spec pair-windows «Окна акции» (design.md, decision 6): a share has no open interest and no funding in its windows.
    /// </summary>
    [Test]
    public async Task The_windows_of_a_share_have_no_open_interest_and_no_funding()
    {
        await using BenchTestApplication api = Api();

        MarketPairResponse sber = await Page(api, "SBER");

        Assert.That(sber.Windows, Has.Count.EqualTo(10));
        Assert.That(sber.Windows!.Select(window => (window.OpenInterestChange, window.FundingSum, window.Status)), Is.All.EqualTo(((double?)null, (double?)null, (string?)null)));
        Assert.That((sber.Windows![3].Change, sber.Windows![3].NetBuys), Is.EqualTo(((double?)0.0062, (double?)28_800_000)));
    }

    private BenchTestApplication Api()
    {
        return new BenchTestApplication(_market, time: new FixedTime(Msk(Monday, 12)), shares: Shares);
    }

    private static async Task<MarketPairResponse> Page(BenchTestApplication api, string symbol)
    {
        HttpResponseMessage response = await api.Http.GetAsync($"/api/market/pairs/{symbol}");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<MarketPairResponse>(Json))!;
    }

    // The windows of SOLUSDT of the mockup: the buy volume of 8 hours is not known and the volume of 12 hours is 0. The
    // statuses: none for 5 minutes (a price of +0.04 %), shorts opening for 15, shorts closing for 30, longs opening for an
    // hour, longs closing for 20 hours.
    private static IReadOnlyList<PairWindow> Windows()
    {
        return
        [
            new PairWindow(5, 0.0004m, 3_100_000m, 13_000m, 0.61m, 0.0002m, 0m) { NetBuys = 682_000m },
            new PairWindow(15, -0.0021m, 9_400_000m, 39_400m, 0.47m, 0.0011m, 0m) { NetBuys = -564_000m },
            new PairWindow(30, 0.0033m, 21_000_000m, 88_000m, 0.52m, -0.0012m, 0m) { NetBuys = 840_000m },
            new PairWindow(60, 0.0062m, 180_000_000m, 756_000m, 0.58m, 0.004m, 0m) { NetBuys = 28_800_000m },
            new PairWindow(240, 0.0185m, 620_000_000m, 2_620_000m, 0.55m, 0.013m, 0m) { NetBuys = 62_000_000m },
            new PairWindow(480, 0.031m, 1_150_000_000m, 4_880_000m, null, 0.026m, 0.000184m),
            new PairWindow(720, 0.0204m, 0m, 0m, null, 0.035m, 0.000184m),
            new PairWindow(960, 0.0112m, 2_080_000_000m, 8_880_000m, 0.51m, 0.022m, 0.00031m) { NetBuys = 41_600_000m },
            new PairWindow(1200, -0.0296m, 2_570_000_000m, 10_900_000m, 0.51m, -0.01m, 0.00031m) { NetBuys = 51_400_000m },
            new PairWindow(1440, null, null, null, null, null, null)
        ];
    }

    private static MarketPair Pair(string symbol)
    {
        return new MarketPair(symbol, 238.42m, 0, 0, 0.0437m, 3_100_000_000m, 4_784_000m, 1_140_000_000m, 0.000184m, null, DateTimeOffset.UtcNow);
    }

    private static MarketPair Share(string symbol)
    {
        return new MarketPair(symbol, 301.5m, 0, 0, 0.01m, 12_400_000_000m, null, null, null, null, DateTimeOffset.UtcNow, InstrumentKind.Moex)
        {
            Exchange = MarketExchange.TInvest,
            Share = new ShareTerms($"uid-{symbol.ToLowerInvariant()}", "Сбер Банк", 10, 0.01m, ShortEnabled: true)
        };
    }
}
