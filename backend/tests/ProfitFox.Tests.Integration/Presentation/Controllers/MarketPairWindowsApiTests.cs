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
    ///     «Окна пары»: seven windows of 1 to 24 hours in order, an empty value null; the share of buys is the buy volume over
    ///     the volume, null without a buy volume or with a volume of 0.
    /// </summary>
    [Test]
    public async Task The_page_of_a_pair_carries_its_seven_windows()
    {
        await using BenchTestApplication api = Api();

        MarketPairResponse sol = await Page(api, "SOLUSDT");

        Assert.That(sol.Windows!.Select(window => window.Hours), Is.EqualTo(new[] { 1, 4, 8, 12, 16, 20, 24 }));
        Assert.That(sol.Windows![0], Is.EqualTo(new PairWindowResponse(1, 0.0062, 180_000_000, 756_000, 0.58, 0.004, 0)));
        Assert.That(sol.Windows![1].BuyShare, Is.EqualTo(0.55).Within(1e-12), "1 441 000 of 2 620 000");
        Assert.That(sol.Windows![2].BuyShare, Is.Null, "the buy volume is not known");
        Assert.That(sol.Windows![3].BuyShare, Is.Null, "a volume of 0");
        Assert.That(sol.Windows![6], Is.EqualTo(new PairWindowResponse(24, null, null, null, null, null, null)));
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

        Assert.That(sber.Windows, Has.Count.EqualTo(7));
        Assert.That(sber.Windows!.Select(window => (window.OpenInterestChange, window.FundingSum)), Is.All.EqualTo(((double?)null, (double?)null)));
        Assert.That(sber.Windows![0].Change, Is.EqualTo(0.0062));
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

    // The windows of SOLUSDT of the mockup: the buy volume of 8 hours is not known and the volume of 12 hours is 0.
    private static IReadOnlyList<PairWindow> Windows()
    {
        return
        [
            new PairWindow(1, 0.0062m, 180_000_000m, 756_000m, 438_480m, 0.004m, 0m),
            new PairWindow(4, 0.0185m, 620_000_000m, 2_620_000m, 1_441_000m, 0.013m, 0m),
            new PairWindow(8, 0.031m, 1_150_000_000m, 4_880_000m, null, 0.026m, 0.000184m),
            new PairWindow(12, 0.0204m, 0m, 0m, 0m, 0.035m, 0.000184m),
            new PairWindow(16, 0.0112m, 2_080_000_000m, 8_880_000m, 4_528_800m, 0.022m, 0.00031m),
            new PairWindow(20, 0.0296m, 2_570_000_000m, 10_900_000m, 5_559_000m, 0.01m, 0.00031m),
            new PairWindow(24, null, null, null, null, null, null)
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
