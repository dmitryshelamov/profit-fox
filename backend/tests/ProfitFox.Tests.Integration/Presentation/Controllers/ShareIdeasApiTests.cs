using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Ideas;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Presentation.Contracts.Errors;
using ProfitFox.Presentation.Contracts.Ideas;
using ProfitFox.Presentation.Contracts.Signals;
using ProfitFox.Presentation.Contracts.Strategies;
using ProfitFox.Tests.Integration.MarketData;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change add-moex-ideas, tasks 2.1 and 2.2: spec strategy-ideas «Включение идей по акциям» through the API — the second
///     inclusion of a strategy, for the shares, apart from the one for the pairs of Bybit.
/// </summary>
[NonParallelizable]
public sealed class ShareIdeasApiTests
{
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);
    private static readonly DateOnly Tuesday = Monday.AddDays(1);
    private static readonly TInvestSettings Shares = new TInvestSettings(Enabled: true, HistoryStart: new DateTimeOffset(2025, 12, 1, 0, 0, 0, TimeSpan.Zero));
    private MarketDataServer _market = null!;

    [SetUp]
    public async Task Start()
    {
        await BenchDatabase.Reset();
        _market = await MarketDataServer.Start();
        _market.Data.Schedule.AddRange(Weekdays(Monday.AddDays(-7), Monday.AddDays(7), start: "09:00").Select(day => new FakeScheduleDay(day)));
    }

    [TearDown]
    public async Task Stop()
    {
        await _market.DisposeAsync();
    }

    [Test]
    public async Task Ideas_on_shares_are_turned_on_and_the_list_of_strategies_gives_them_apart()
    {
        await using BenchTestApplication api = Api(shares: true);
        await CreateStrategy(api, "breakout-long", CloseUp(), "idea");

        HttpResponseMessage on = await api.Http.PutAsJsonAsync("/api/strategies/breakout-long/ideas", new StrategyIdeasRequest(true, ["1h", "4h"], "tinvest"), Json);

        Assert.That(on.StatusCode, Is.EqualTo(HttpStatusCode.OK), await on.Content.ReadAsStringAsync());
        StrategyListItem item = await Item(api, "breakout-long");
        Assert.That(item.ShareIdeas, Is.Not.Null);
        Assert.That((item.ShareIdeas!.Enabled, item.ShareIdeas.Timeframes, item.ShareIdeas.Exchange), Is.EqualTo((true, new[] { "1h", "4h" }, "tinvest"))
            .Using<(bool, IReadOnlyList<string>, string)>((a, b) => a.Item1 == b.Item1 && a.Item2.SequenceEqual(b.Item2) && a.Item3 == b.Item3));
        Assert.That(item.Ideas, Is.Null, "the inclusion for the pairs was never set");
    }

    [Test]
    public async Task Turning_the_pairs_off_leaves_the_shares_on_and_a_request_without_an_exchange_is_of_Bybit()
    {
        await using BenchTestApplication api = Api(shares: true);
        await CreateStrategy(api, "breakout-long", CloseUp(), "idea");
        await Put(api, "breakout-long", new StrategyIdeasRequest(true, ["4h"]));
        await Put(api, "breakout-long", new StrategyIdeasRequest(true, ["1h"], "tinvest"));

        await Put(api, "breakout-long", new StrategyIdeasRequest(false, ["4h"]));

        StrategyListItem item = await Item(api, "breakout-long");
        Assert.That((item.Ideas!.Enabled, item.Ideas.Timeframes, item.Ideas.Exchange), Is.EqualTo((false, new[] { "4h" }, "bybit"))
            .Using<(bool, IReadOnlyList<string>, string)>((a, b) => a.Item1 == b.Item1 && a.Item2.SequenceEqual(b.Item2) && a.Item3 == b.Item3));
        Assert.That((item.ShareIdeas!.Enabled, item.ShareIdeas.Timeframes), Is.EqualTo((true, new[] { "1h" }))
            .Using<(bool, IReadOnlyList<string>)>((a, b) => a.Item1 == b.Item1 && a.Item2.SequenceEqual(b.Item2)));
    }

    [Test]
    public async Task The_day_timeframe_funding_an_unknown_exchange_and_the_shares_off_are_refused()
    {
        await using BenchTestApplication api = Api(shares: true);
        await CreateStrategy(api, "breakout-long", CloseUp(), "idea");
        Guid signal = await CreateSignal(api, "funding-high", ReferenceSignals.H0001());
        await CreateStrategy(api, "funding-short", StrategiesTests.Strategy(signal), "idea");
        await Put(api, "funding-short", new StrategyIdeasRequest(true, ["4h"]));

        HttpResponseMessage day = await api.Http.PutAsJsonAsync("/api/strategies/breakout-long/ideas", new StrategyIdeasRequest(true, ["1h", "1d"], "tinvest"), Json);
        HttpResponseMessage funding = await api.Http.PutAsJsonAsync("/api/strategies/funding-short/ideas", new StrategyIdeasRequest(true, ["1h"], "tinvest"), Json);
        HttpResponseMessage unknown = await api.Http.PutAsJsonAsync("/api/strategies/breakout-long/ideas", new StrategyIdeasRequest(true, ["1h"], "moex"), Json);

        Assert.That(await Errors(day), Is.EqualTo(new[] { ("NotOnShares", (string?)"timeframes", (string?)null) }));
        (string Code, string? Field, string? Node)[] fundingErrors = await Errors(funding);
        Assert.That(fundingErrors.Select(error => error.Code), Is.EqualTo(new[] { "NotOnShares" }));
        Assert.That(fundingErrors.Single().Node, Is.Not.Null, "the error is at the node of the funding rate");
        Assert.That(await Errors(unknown), Is.EqualTo(new[] { ("UnknownExchange", (string?)"exchange", (string?)null) }));
        StrategyListItem item = await Item(api, "funding-short");
        Assert.That((item.Ideas!.Enabled, item.ShareIdeas), Is.EqualTo((true, (StrategyIdeasResponse?)null)), "the inclusion of Bybit stays, none for the shares");
    }

    [Test]
    public async Task With_the_shares_off_an_inclusion_for_shares_is_refused()
    {
        await using BenchTestApplication api = Api(shares: false);
        await CreateStrategy(api, "breakout-long", CloseUp(), "idea");

        HttpResponseMessage off = await api.Http.PutAsJsonAsync("/api/strategies/breakout-long/ideas", new StrategyIdeasRequest(true, ["1h"], "tinvest"), Json);

        Assert.That(await Errors(off), Is.EqualTo(new[] { ("SharesOff", (string?)"exchange", (string?)null) }));
    }

    // Task 6.1: spec strategy-ideas «Идеи акций в списках и сводке», «Идея акции в списке», and «Результат сейчас при закрытых
    // торгах»: at noon two hours of the four are left and the trading goes; at 23:00 the same two hours and the trading closed.
    [TestCase(12, false)]
    [TestCase(23, true)]
    public async Task An_open_idea_of_a_share_in_the_list_carries_its_exchange_currency_and_trading_time_left(int hour, bool closed)
    {
        await BenchServices.Get<IMarketPairRepository>().ReplaceAsync(
            [new MarketPair("SBER", 300, 0, 0, 0, 1_000_000, null, null, null, null, Msk(Monday, 10), InstrumentKind.Moex) { Exchange = MarketExchange.TInvest }],
            CancellationToken.None);
        var idea = new Idea
        {
            Id = Guid.NewGuid(),
            StrategyId = Guid.NewGuid(),
            StrategyName = "breakout-long",
            StrategyVersion = 7,
            Timeframe = TimeSpan.FromHours(1),
            Symbol = "SBER",
            Exchange = MarketExchange.TInvest,
            Side = EntrySide.Long,
            Moment = Msk(Monday, 10),
            Size = 10_000,
            After = TimeSpan.FromHours(4),
            Until = Msk(Monday, 14),
            CandleClose = 300
        };
        await BenchServices.Get<IIdeaRepository>().AddAsync(idea, CancellationToken.None);
        await BenchServices.Get<IIdeaRepository>().AddAsync(ProfitFox.Tests.Shared.Generators.Domain.Entities.Ideas.IdeaGenerator.Generate(), CancellationToken.None);
        await using var api = new BenchTestApplication(_market, time: new FixedTime(Msk(Monday, hour)), shares: Shares);

        IdeaPageResponse moex = (await api.Http.GetFromJsonAsync<IdeaPageResponse>("/api/ideas?kind=moex", Json))!;
        IdeaPageResponse all = (await api.Http.GetFromJsonAsync<IdeaPageResponse>("/api/ideas", Json))!;

        IdeaResponse share = moex.Items.Single();
        long left = (long)TimeSpan.FromHours(hour == 12 ? 2 : 0).TotalMilliseconds;
        Assert.That((share.Symbol, share.Exchange, share.Currency, share.TradingClosed), Is.EqualTo(("SBER", "tinvest", "RUB", closed)));
        Assert.That(share.Left, Is.EqualTo(left), "four hours from 10:00 end at 14:00");
        IdeaResponse pair = all.Items.Single(item => item.Symbol == "BTCUSDT");
        Assert.That((pair.Exchange, pair.Currency, pair.Left, pair.TradingClosed), Is.EqualTo(("bybit", "USDT", (long?)null, false)));
    }

    // Task 6.2: spec strategy-ideas «Состояние сканера по акциям» («Ночь») and «Неполный прогрев акций» («Год истории на 4h»,
    // «Хватает»): the state of the live data gives the trading of the shares and their warm-up by timeframe.
    [Test]
    public async Task The_state_of_the_scanner_gives_the_trading_and_the_warm_up_of_the_shares()
    {
        IScannerLeaseRepository lease = BenchServices.Get<IScannerLeaseRepository>();
        await lease.TakeAsync("w-1", TimeSpan.FromMinutes(5), CancellationToken.None);
        await lease.ReportAsync(
            "w-1",
            Msk(Monday, 1),
            1081,
            1081,
            CancellationToken.None,
            shares: new ShareScannerState(false, Msk(Tuesday, 9), false, new Dictionary<string, int> { ["4h"] = 750, ["1h"] = 1200 }, 1200));
        await using BenchTestApplication api = Api(shares: true);

        ScannerStateResponse state = (await api.Http.GetFromJsonAsync<ScannerStateResponse>("/api/ideas/state", Json))!;

        Assert.That((state.Warmed, state.Pairs), Is.EqualTo((1081, 1081)));
        Assert.That(state.Shares, Is.Not.Null);
        Assert.That((state.Shares!.Open, state.Shares.NextOpen, state.Shares.Silent), Is.EqualTo((false, (long?)Msk(Tuesday, 9).ToUnixTimeMilliseconds(), false)));
        Assert.That(state.Shares.Warmup, Is.EqualTo(new[] { new ShareWarmupResponse("1h", 1200, 1200), new ShareWarmupResponse("4h", 750, 1200) }));
    }

    /// <summary>
    ///     A strategy of a category of ideas on the candle alone: long the first time the close is above 100, for 4h, with a
    ///     stop of 0.02.
    /// </summary>
    public static JsonObject CloseUp()
    {
        return JsonNode.Parse(
            """
            {
              "formatVersion": 1,
              "nodes": [
                { "id": "c", "kind": "candle" },
                { "id": "up", "kind": "compare", "settings": { "operation": "gt" }, "inputs": { "b": 100 } },
                { "id": "first", "kind": "first-time" },
                { "id": "enter", "kind": "enter", "settings": { "side": "long" }, "inputs": { "size": 100 } },
                { "id": "position", "kind": "position" },
                { "id": "close-after", "kind": "close-after", "inputs": { "after": "4h" } },
                { "id": "stop", "kind": "stop-loss", "inputs": { "distance": 0.02 } }
              ],
              "wires": [
                { "from": "c.close", "to": "up.a" },
                { "from": "up.result", "to": "first.value" },
                { "from": "first.event", "to": "enter.when" },
                { "from": "enter.order", "to": "position.orders" },
                { "from": "position.position", "to": "close-after.position" },
                { "from": "close-after.order", "to": "position.orders" },
                { "from": "position.position", "to": "stop.position" },
                { "from": "stop.order", "to": "position.orders" }
              ]
            }
            """)!.AsObject();
    }

    private BenchTestApplication Api(bool shares)
    {
        return new BenchTestApplication(_market, time: new FixedTime(Msk(Monday, 12)), shares: shares ? Shares : null);
    }

    private static async Task Put(BenchTestApplication api, string strategy, StrategyIdeasRequest request)
    {
        HttpResponseMessage response = await api.Http.PutAsJsonAsync($"/api/strategies/{strategy}/ideas", request, Json);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
    }

    private static async Task<StrategyListItem> Item(BenchTestApplication api, string name)
    {
        return (await api.Http.GetFromJsonAsync<StrategyListItem[]>("/api/strategies", Json))!.Single(item => item.Name == name);
    }

    private static async Task<(string Code, string? Field, string? Node)[]> Errors(HttpResponseMessage response)
    {
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity), await response.Content.ReadAsStringAsync());
        return [.. (await response.Content.ReadFromJsonAsync<ErrorResponse>(Json))!.Errors.Select(error => (error.Code, error.Field, error.Node))];
    }

    private static async Task<Guid> CreateSignal(BenchTestApplication api, string name, JsonObject graph)
    {
        HttpResponseMessage created = await api.Http.PostAsJsonAsync("/api/signals", new JsonObject { ["name"] = name, ["graph"] = graph, ["layout"] = new JsonObject() }, Json);
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created), await created.Content.ReadAsStringAsync());
        return (await created.Content.ReadFromJsonAsync<SignalResponse>(Json))!.Id;
    }

    private static async Task CreateStrategy(BenchTestApplication api, string name, JsonObject graph, string kind)
    {
        HttpResponseMessage created = await api.Http.PostAsJsonAsync("/api/strategies", new JsonObject { ["name"] = name, ["graph"] = graph, ["layout"] = new JsonObject(), ["kind"] = kind }, Json);
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created), await created.Content.ReadAsStringAsync());
    }
}
