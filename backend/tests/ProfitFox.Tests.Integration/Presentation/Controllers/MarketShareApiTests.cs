using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Presentation.Contracts.Filters;
using ProfitFox.Presentation.Contracts.Instruments;
using ProfitFox.Presentation.Contracts.Ideas;
using ProfitFox.Presentation.Contracts.Market;
using ProfitFox.Tests.Integration.MarketData;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change add-moex-shares, tasks 8.2 and 8.3: spec market-overview «Список пар рынка», «Акции в списке рынка», «Страница
///     акции», «График акции» and spec saved-filters «Поля рынка у акций» over the API with the shares on.
/// </summary>
[NonParallelizable]
public sealed class MarketShareApiTests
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
        _market.Data.CoveredFroms["sber"] = Msk(2024, 11, 4, 0);
        await BenchServices.Get<IMarketPairRepository>().ReplaceAsync(
            [
                Pair("BTCUSDT", InstrumentKind.Crypto, turnover: 9_000_000_000m),
                Pair("TSLAUSDT", InstrumentKind.Stock, turnover: 5_000_000m),
                Share("SBER", "Сбер Банк", turnover: 12_400_000_000m),
                Share("GAZP", "Газпром", turnover: 3_000_000_000m)
            ],
            CancellationToken.None);
    }

    [TearDown]
    public async Task Stop()
    {
        await _market.DisposeAsync();
    }

    [Test]
    public async Task The_kind_moex_gives_only_the_shares_with_the_exchange_tinvest_in_roubles_and_their_terms()
    {
        await using BenchTestApplication api = Api(Msk(Monday, 12));

        MarketPageResponse page = await Market(api, "?kind=moex");

        Assert.That(page.Items.Select(row => row.Symbol), Is.EquivalentTo(new[] { "SBER", "GAZP" }));
        Assert.That(page.Items.Select(row => (row.Kind, row.Exchange, row.Currency)).Distinct(), Is.EqualTo(new[] { ("moex", "tinvest", "RUB") }));
        MarketPairResponse sber = page.Items.Single(row => row.Symbol == "SBER");
        Assert.That(sber.Share, Is.EqualTo(new ShareTermsResponse("uid-sber", "Сбер Банк", 10, 0.01, ShortEnabled: true)));
        Assert.That((sber.OpenInterest, sber.FundingRate), Is.EqualTo(((double?)null, (double?)null)));
    }

    [Test]
    public async Task A_row_of_a_pair_carries_bybit_and_USDT_and_the_kinds_count_apart()
    {
        await using BenchTestApplication api = Api(Msk(Monday, 12));

        MarketPageResponse stock = await Market(api, "?kind=stock");
        MarketPageResponse all = await Market(api, "");

        Assert.That(stock.Items.Select(row => (row.Symbol, row.Exchange, row.Currency, row.Share)), Is.EqualTo(new[] { ("TSLAUSDT", "bybit", "USDT", (ShareTermsResponse?)null) }));
        Assert.That(all.Total, Is.EqualTo(4));
    }

    [TestCase("asc")]
    [TestCase("desc")]
    public async Task By_open_interest_the_shares_stand_after_every_pair(string direction)
    {
        await using BenchTestApplication api = Api(Msk(Monday, 12));

        MarketPageResponse page = await Market(api, $"?sort=openInterest&direction={direction}");

        Assert.That(page.Items.Select(row => row.Exchange).TakeLast(2), Is.All.EqualTo("tinvest"));
    }

    [Test]
    public async Task By_turnover_roubles_and_USDT_are_sorted_as_numbers()
    {
        await using BenchTestApplication api = Api(Msk(Monday, 12));

        MarketPageResponse page = await Market(api, "?sort=turnover24h&direction=desc");

        Assert.That(page.Items.Select(row => row.Symbol), Is.EqualTo(new[] { "SBER", "BTCUSDT", "GAZP", "TSLAUSDT" }));
    }

    [TestCase("сбер", "SBER")]
    [TestCase("СБЕР", "SBER")]
    [TestCase("gaz", "GAZP")]
    [TestCase("btc", "BTCUSDT")]
    public async Task The_search_finds_a_share_by_a_part_of_its_ticker_or_of_its_name(string search, string symbol)
    {
        await using BenchTestApplication api = Api(Msk(Monday, 12));

        MarketPageResponse page = await Market(api, $"?search={Uri.EscapeDataString(search)}");

        Assert.That(page.Items.Select(row => row.Symbol), Is.EqualTo(new[] { symbol }));
    }

    [Test]
    public async Task An_unknown_kind_is_still_refused()
    {
        await using BenchTestApplication api = Api(Msk(Monday, 12));

        HttpResponseMessage response = await api.Http.GetAsync("/api/market/pairs?kind=spot");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("moex"));
    }

    [Test]
    public async Task The_ideas_of_the_kind_moex_are_none_and_the_list_works()
    {
        await using BenchTestApplication api = Api(Msk(Monday, 12));

        IdeaPageResponse ideas = (await api.Http.GetFromJsonAsync<IdeaPageResponse>("/api/ideas?kind=moex", Json))!;

        Assert.That(ideas.Total, Is.Zero);
    }

    [Test]
    public async Task A_condition_on_the_turnover_compares_millions_of_roubles_and_one_on_funding_takes_no_share()
    {
        await using BenchTestApplication api = Api(Msk(Monday, 12));

        FilterResponse turnover = await Filter(api, "Оборот", new FilterConditionDto("turnover24h", "gt", "100"));
        FilterResponse funding = await Filter(api, "Фандинг", new FilterConditionDto("fundingRate", "ge", "0.03"));
        MarketPageResponse big = await Market(api, $"?kind=moex&filter={turnover.Id}");
        MarketPageResponse funded = await Market(api, $"?kind=moex&filter={funding.Id}");

        Assert.That(big.Items.Select(row => row.Symbol), Is.EquivalentTo(new[] { "SBER", "GAZP" }), "12 400 and 3 000 million roubles");
        Assert.That(funded.Items, Is.Empty);
    }

    [Test]
    public async Task The_page_of_SBER_at_12_00_says_the_trading_goes()
    {
        await using BenchTestApplication api = Api(Msk(Monday, 12));

        MarketPairResponse sber = await Page(api, "SBER");

        Assert.That((sber.Kind, sber.Exchange, sber.Currency), Is.EqualTo(("moex", "tinvest", "RUB")));
        Assert.That(sber.Share!.Name, Is.EqualTo("Сбер Банк"));
        Assert.That(sber.Trading, Is.EqualTo(new TradingStateResponse(Open: true, NextOpen: null)));
    }

    [Test]
    public async Task The_page_of_SBER_at_20_30_on_Monday_says_the_trading_opens_on_Tuesday_at_10_00()
    {
        await using BenchTestApplication api = Api(Msk(Monday, 20, 30));

        MarketPairResponse sber = await Page(api, "SBER");

        Assert.That(sber.Trading, Is.EqualTo(new TradingStateResponse(Open: false, Msk(Monday.AddDays(1), 10).ToUnixTimeMilliseconds())));
    }

    [Test]
    public async Task Without_the_next_day_in_the_schedule_the_page_says_only_that_the_trading_is_closed()
    {
        _market.Data.Schedule.RemoveAll(day => day.Day.Date > Monday);
        await using BenchTestApplication api = Api(Msk(Monday, 20, 30));

        MarketPairResponse sber = await Page(api, "SBER");

        Assert.That(sber.Trading, Is.EqualTo(new TradingStateResponse(Open: false, NextOpen: null)));
    }

    [Test]
    public async Task The_chart_of_SBER_on_4h_is_a_page_of_500_candles_of_the_sessions_and_the_page_before_another_500()
    {
        await using BenchTestApplication api = Api(Msk(Monday, 20));

        PairChartResponse first = await Chart(api, "SBER", "4h", before: null);
        PairChartResponse second = await Chart(api, "SBER", "4h", before: first.Candles[0].OpenTime);

        Assert.That(first.Candles, Has.Count.EqualTo(500));
        Assert.That(second.Candles, Has.Count.EqualTo(500));
        Assert.That(second.Candles[^1].OpenTime, Is.LessThan(first.Candles[0].OpenTime));
        Assert.That(first.Candles.Select(candle => TimeOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(candle.OpenTime).UtcDateTime + TradingCalendar.Moscow)).Distinct().Order(), Is.EqualTo(new[] { new TimeOnly(10, 0), new TimeOnly(14, 0), new TimeOnly(18, 0) }), "no candle of the evening");
        Assert.That(first.Funding, Is.Empty);
        Assert.That(_market.Data.RestRequests, Has.None.StartsWith("funding"), "a share has no funding to read");
    }

    // Second round, finding 9: the end of the history comes from the backend, not from the length of the page.
    [Test]
    public async Task The_chart_of_a_quiet_share_is_shorter_than_500_and_not_the_end_of_its_history()
    {
        _market.Data.QuietAt = (id, open) => id == "sber" && open.Hour % 2 == 0;
        await using BenchTestApplication api = Api(Msk(Monday, 20));

        PairChartResponse first = await Chart(api, "SBER", "1h", before: null);
        PairChartResponse oldest = await Chart(api, "SBER", "1h", before: Msk(2024, 11, 6, 12).ToUnixTimeMilliseconds());

        Assert.That(first.Candles, Has.Count.LessThan(500));
        Assert.That(first.HistoryEnd, Is.False, "there is history before the page");
        Assert.That(oldest.HistoryEnd, Is.True, "the service covers the share from 2024-11-04");
    }

    // Third round, finding N1: an uncovered window at the fresh edge or in the middle of a page does not end the history —
    // only the earliest windows of a page left uncovered do.
    [Test]
    public async Task The_chart_of_SBER_opened_at_14_00_30_before_the_service_covered_the_last_hour_is_not_the_end_of_its_history()
    {
        _market.Data.CoveredLags["sber"] = TimeSpan.FromMinutes(1);
        await using BenchTestApplication api = Api(Msk(Monday, 14).AddSeconds(30));

        PairChartResponse first = await Chart(api, "SBER", "4h", before: null);
        PairChartResponse second = await Chart(api, "SBER", "4h", before: first.Candles[0].OpenTime);
        _market.Data.CoveredLags.Clear();
        PairChartResponse again = await Chart(api, "SBER", "4h", before: null);

        Assert.That(first.Candles[^1].OpenTime, Is.EqualTo(Msk(Monday.AddDays(-3), 18).ToUnixTimeMilliseconds()), "the window 10:00–14:00 has no candle yet");
        Assert.That(first.HistoryEnd, Is.False, "the earlier history is still loaded on a scroll back");
        Assert.That((second.Candles.Count, second.HistoryEnd), Is.EqualTo((500, false)));
        Assert.That(again.Candles[^1].OpenTime, Is.EqualTo(Msk(Monday, 10).ToUnixTimeMilliseconds()), "the candle appears on the next read");
    }

    [Test]
    public async Task The_chart_of_a_share_with_a_hole_in_its_history_has_a_gap_and_still_loads_what_is_before_the_hole()
    {
        _market.Data.Holes["sber"] = [(Msk(2026, 11, 2, 0), Msk(2026, 11, 3, 0))];
        await using BenchTestApplication api = Api(Msk(Monday, 20));

        PairChartResponse first = await Chart(api, "SBER", "4h", before: null);
        PairChartResponse second = await Chart(api, "SBER", "4h", before: first.Candles[0].OpenTime);

        Assert.That(first.Candles, Has.Count.EqualTo(497));
        Assert.That(first.Candles.Select(candle => candle.OpenTime), Has.None.InRange(Msk(2026, 11, 2, 0).ToUnixTimeMilliseconds(), Msk(2026, 11, 3, 0).ToUnixTimeMilliseconds()), "a gap, not a candle");
        Assert.That(first.HistoryEnd, Is.False);
        Assert.That((second.Candles.Count, second.HistoryEnd), Is.EqualTo((500, false)));
    }

    [Test]
    public async Task A_page_of_a_pair_is_the_end_of_its_history_when_it_is_shorter_than_500()
    {
        await using BenchTestApplication api = Api(Msk(Monday, 20));

        PairChartResponse first = await Chart(api, "BTCUSDT", "1h", before: null);
        PairChartResponse oldest = await Chart(api, "BTCUSDT", "1h", before: FakeMarketData.CoveredFrom.AddDays(3).ToUnixTimeMilliseconds());

        Assert.That((first.Candles.Count, first.HistoryEnd), Is.EqualTo((500, false)));
        Assert.That(oldest.HistoryEnd, Is.True);
    }

    [Test]
    public async Task The_chart_of_a_share_the_service_still_loads_says_it_loads()
    {
        _market.Data.Loading.Add("sber");
        await using BenchTestApplication api = Api(Msk(Monday, 20));

        PairChartResponse chart = await Chart(api, "SBER", "1h", before: null);

        Assert.That(chart.Loading, Is.True);
        Assert.That(chart.Candles, Is.Empty);
    }

    [Test]
    public async Task The_form_of_a_run_gets_the_shares_with_their_default_rates_and_none_while_they_are_off()
    {
        await using BenchTestApplication on = Api(Msk(Monday, 12));
        await using var off = new BenchTestApplication(_market, time: new FixedTime(Msk(Monday, 12)));

        SharesResponse shares = (await on.Http.GetFromJsonAsync<SharesResponse>("/api/instruments/shares", Json))!;
        int reads = _market.Data.SharesCatalogReads;
        SharesResponse none = (await off.Http.GetFromJsonAsync<SharesResponse>("/api/instruments/shares", Json))!;

        Assert.That((shares.Enabled, shares.Fee, shares.ShortNightFee), Is.EqualTo((true, 0.0005, 0.0007)));
        Assert.That(shares.Shares.Select(share => (share.Symbol, share.Name)), Is.EqualTo(new[] { ("GAZP", ""), ("SBER", "Сбер Банк") }));
        Assert.That((none.Enabled, none.Shares.Count), Is.EqualTo((false, 0)));
        Assert.That(_market.Data.SharesCatalogReads, Is.EqualTo(reads), "the shares off ask nothing");
    }

    [Test]
    public async Task A_share_has_no_open_interest_to_read()
    {
        await using BenchTestApplication api = Api(Msk(Monday, 20));

        PairOpenInterestResponse interest = (await api.Http.GetFromJsonAsync<PairOpenInterestResponse>("/api/market/pairs/SBER/chart/open-interest?timeframe=4h", Json))!;

        Assert.That(interest.OpenInterest, Is.Empty);
        Assert.That(_market.Data.RestRequests, Has.None.StartsWith("open-interest"));
    }

    // Second round, finding 3: the pairs are looked up first, the shares only on a miss, and their failure is their own.
    [Test]
    public async Task With_the_catalog_of_shares_failing_a_pair_answers_and_an_unknown_symbol_is_not_found()
    {
        _market.Data.SharesCatalogFailure = 503;
        await using BenchTestApplication api = Api(Msk(Monday, 12));

        HttpResponseMessage page = await api.Http.GetAsync("/api/market/pairs/BTCUSDT");
        HttpResponseMessage chart = await api.Http.GetAsync("/api/market/pairs/BTCUSDT/chart?timeframe=1h");
        int sharesReadForThePair = _market.Data.SharesCatalogReads;
        HttpResponseMessage unknown = await api.Http.GetAsync("/api/market/pairs/NOSUCH");
        HttpResponseMessage unknownChart = await api.Http.GetAsync("/api/market/pairs/NOSUCH/chart?timeframe=1h");
        HttpResponseMessage chartAfter = await api.Http.GetAsync("/api/market/pairs/BTCUSDT/chart?timeframe=1h");

        Assert.That(page.StatusCode, Is.EqualTo(HttpStatusCode.OK), await page.Content.ReadAsStringAsync());
        Assert.That(chart.StatusCode, Is.EqualTo(HttpStatusCode.OK), await chart.Content.ReadAsStringAsync());
        Assert.That(sharesReadForThePair, Is.Zero, "the page of a pair reads no shares");
        Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), await unknown.Content.ReadAsStringAsync());
        Assert.That(unknownChart.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), await unknownChart.Content.ReadAsStringAsync());
        Assert.That(chartAfter.StatusCode, Is.EqualTo(HttpStatusCode.OK), "the failure of the shares is not remembered for the pairs");
    }

    // Third round, finding N4: an answer of the catalog of shares that cannot be read is the catalog that did not answer —
    // an unknown symbol is not found, not an error of the bench.
    [TestCase("{ \"items\": [] }", TestName = "With_the_catalog_of_shares_answering_an_object_an_unknown_symbol_is_not_found")]
    [TestCase("[ { \"id\": \"sber\", ", TestName = "With_the_catalog_of_shares_cut_short_an_unknown_symbol_is_not_found")]
    [TestCase("[ { \"listing\": { \"exchange\": \"tinvest\", \"uid\": \"u\", \"ticker\": \"NOID\", \"rules\": { \"tickSize\": 0.01, \"quantityStep\": 1 } }, \"delistedAt\": null } ]", TestName = "With_an_item_of_the_catalog_of_shares_without_an_id_an_unknown_symbol_is_not_found")]
    public async Task With_a_malformed_catalog_of_shares_a_pair_answers_and_an_unknown_symbol_is_not_found(string catalog)
    {
        _market.Data.SharesCatalog = catalog;
        await using BenchTestApplication api = Api(Msk(Monday, 12));

        HttpResponseMessage unknown = await api.Http.GetAsync("/api/market/pairs/NOSUCH");
        HttpResponseMessage unknownChart = await api.Http.GetAsync("/api/market/pairs/NOSUCH/chart?timeframe=1h");
        HttpResponseMessage unknownLive = await api.Http.GetAsync("/api/market/pairs/NOSUCH/live?timeframe=1h");
        HttpResponseMessage noId = await api.Http.GetAsync("/api/market/pairs/NOID");
        HttpResponseMessage pair = await api.Http.GetAsync("/api/market/pairs/BTCUSDT");

        Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), await unknown.Content.ReadAsStringAsync());
        Assert.That(unknownChart.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), await unknownChart.Content.ReadAsStringAsync());
        Assert.That(unknownLive.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), await unknownLive.Content.ReadAsStringAsync());
        Assert.That(noId.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "a share without an id is not in the set");
        Assert.That(pair.StatusCode, Is.EqualTo(HttpStatusCode.OK), await pair.Content.ReadAsStringAsync());
    }

    [Test]
    public async Task The_page_and_the_chart_of_a_share_read_the_catalog_of_Bybit_once_together()
    {
        await using BenchTestApplication api = Api(Msk(Monday, 20));

        await Page(api, "SBER");
        int byThePage = _market.Data.CatalogReads;
        await Chart(api, "SBER", "1h", before: null);

        Assert.That(byThePage, Is.EqualTo(1));
        // Change redesign-pair-page, defect 3a of the stand: the page and the chart share the lists of ChartPairs.
        Assert.That(_market.Data.CatalogReads, Is.EqualTo(1), "the page and the chart read the pairs once together");
    }

    private BenchTestApplication Api(DateTimeOffset now)
    {
        return new BenchTestApplication(_market, time: new FixedTime(now), shares: Shares);
    }

    private static async Task<MarketPageResponse> Market(BenchTestApplication api, string query)
    {
        HttpResponseMessage response = await api.Http.GetAsync($"/api/market/pairs{query}");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<MarketPageResponse>(Json))!;
    }

    private static async Task<MarketPairResponse> Page(BenchTestApplication api, string symbol)
    {
        HttpResponseMessage response = await api.Http.GetAsync($"/api/market/pairs/{symbol}");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<MarketPairResponse>(Json))!;
    }

    private static async Task<PairChartResponse> Chart(BenchTestApplication api, string symbol, string timeframe, long? before)
    {
        HttpResponseMessage response = await api.Http.GetAsync($"/api/market/pairs/{symbol}/chart?timeframe={timeframe}{(before is { } at ? $"&before={at}" : "")}");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PairChartResponse>(Json))!;
    }

    private static async Task<FilterResponse> Filter(BenchTestApplication api, string name, FilterConditionDto condition)
    {
        HttpResponseMessage created = await api.Http.PostAsJsonAsync("/api/filters", new SaveFilterRequest(name, "market", [condition]), Json);
        Assert.That(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        return (await created.Content.ReadFromJsonAsync<FilterResponse>(Json))!;
    }

    private static MarketPair Pair(string symbol, InstrumentKind kind, decimal turnover)
    {
        return new MarketPair(symbol, 100, 0, 0, 0, turnover, 1000, 100_000, 0.0004m, null, DateTimeOffset.UtcNow, kind);
    }

    private static MarketPair Share(string symbol, string name, decimal turnover)
    {
        return new MarketPair(symbol, 301.5m, 0, 0, 0.01m, turnover, null, null, null, null, DateTimeOffset.UtcNow, InstrumentKind.Moex)
        {
            Exchange = MarketExchange.TInvest,
            Share = new ShareTerms($"uid-{symbol.ToLowerInvariant()}", name, 10, 0.01m, ShortEnabled: true)
        };
    }
}
