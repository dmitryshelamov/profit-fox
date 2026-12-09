using System.Globalization;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Queries.Market;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Tests.Unit.Application.Services.Ideas;
using ProfitFox.Tests.Shared.Logging;
using ProfitFox.Tests.Unit.Application.Services.Market;

namespace ProfitFox.Tests.Unit.Application.Queries.Market;

/// <summary>
///     Change redesign-pair-page, task 9.3: the tab «Спот и монета» of a pair (spec pair-spot) — the basis on the last common
///     closed minute, the turnovers of 24 hours, the net buys of the contract and of the spot over 1, 4 and 24 hours with
///     the word of who leads the price, the open interest of the coin over its contracts in USDT and USDC — and the answer
///     kept 60 seconds (design.md, decision 6).
/// </summary>
public sealed class GetPairSpotQueryHandlerTests
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 11, 22, 14, 37, 5, TimeSpan.Zero);
    private static readonly DateTimeOffset Minute1436 = new DateTimeOffset(2026, 11, 22, 14, 36, 0, TimeSpan.Zero);
    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);
    private static readonly CoinListing[] Sol = [Perpetual("SOLUSDT", "SOL"), Spot("spot-sol", "SOLUSDT", "SOL"), Perpetual("SOLPERP", "SOL", "USDC", "usdc-sol")];

    // Scenario «Фьючерс дороже».
    [Test]
    public async Task The_basis_is_that_of_the_closes_of_the_last_common_closed_minute()
    {
        var history = new SpotHistory();
        history.Minutes["SOLUSDT-id"] = [(Minute1436.AddMinutes(-1), 238.30m), (Minute1436, 238.42m)];
        history.Minutes["spot-sol"] = [(Minute1436.AddMinutes(-1), 238.10m), (Minute1436, 238.20m)];

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.SpotSymbol, Is.EqualTo("SOLUSDT"));
        Assert.That(spot.Basis, Is.EqualTo((238.42m / 238.20m) - 1));
        Assert.That(spot.BasisMinute, Is.EqualTo(Minute1436));
        Assert.That(Math.Round(spot.Basis!.Value * 100, 2), Is.EqualTo(0.09m));
    }

    [Test]
    public async Task The_basis_is_on_the_last_minute_both_markets_traded_in()
    {
        var history = new SpotHistory();
        history.Minutes["SOLUSDT-id"] = [(Minute1436.AddMinutes(-1), 238.30m), (Minute1436, 238.42m)];
        history.Minutes["spot-sol"] = [(Minute1436.AddMinutes(-1), 238.10m)];

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Basis, Is.EqualTo((238.30m / 238.10m) - 1));
        Assert.That(spot.BasisMinute, Is.EqualTo(Minute1436.AddMinutes(-1)));
    }

    // Scenario «Спот молчит».
    [Test]
    public async Task With_the_last_minute_of_the_spot_20_minutes_ago_the_basis_is_empty()
    {
        var history = new SpotHistory();
        history.Minutes["SOLUSDT-id"] = [(Minute1436, 238.42m)];
        history.Minutes["spot-sol"] = [(Minute1436.AddMinutes(-20), 238.20m)];

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Basis, Is.Null);
        Assert.That(spot.BasisMinute, Is.Null);
    }

    // Scenario «Фьючерс в восемь раз больше»: the turnover of the contract is that of the header.
    [Test]
    public async Task The_turnovers_of_24_hours_are_those_of_the_header_and_of_the_spot_candles()
    {
        var history = new SpotHistory { SpotTurnover = 380_000_000m / 288 };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.ContractTurnover, Is.EqualTo(3_100_000_000m));
        Assert.That(spot.SpotTurnover, Is.EqualTo(380_000_000m).Within(0.0001m));
    }

    // Scenario «Сутки»: on the contract the buyers started 1 580 of 3 100 million — +60 million; the net buys of the contract
    // are those of the windows of its snapshot.
    [Test]
    public async Task The_net_buys_of_the_contract_are_those_of_its_windows_and_of_the_spot_are_counted_from_its_candles()
    {
        // On the spot the buyers start 60 % of the volume of every candle: the net buys are 20 % of the turnover.
        var history = new SpotHistory { SpotTurnover = 1_000_000m, SpotBuyShare = 0.6m };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Periods.Select(period => period.Hours), Is.EqualTo(new[] { 1, 4, 24 }));
        Assert.That(spot.Periods[2].ContractNetBuys, Is.EqualTo(60_000_000m));
        Assert.That(spot.Periods.Select(period => period.SpotNetBuys), Is.EqualTo(new decimal?[] { 12 * 200_000m, 48 * 200_000m, 288 * 200_000m }));
    }

    // Scenario «Покупки неизвестны».
    [Test]
    public async Task Without_the_buy_volume_of_the_spot_older_than_6_hours_the_net_buys_of_24_hours_are_empty()
    {
        var history = new SpotHistory { SpotTurnover = 1_000_000m, SpotBuyShare = 0.6m, BuyKnownSince = Now - TimeSpan.FromHours(6) };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Periods[0].SpotNetBuys, Is.Not.Null);
        Assert.That(spot.Periods[1].SpotNetBuys, Is.Not.Null);
        Assert.That(spot.Periods[2].SpotNetBuys, Is.Null);
    }

    // Scenario «Рост на фьючерсе»: over 4 hours the contract +18 million of 620, the spot −4 million of 50.
    [Test]
    public async Task Buys_of_the_contract_and_sales_of_the_spot_are_the_futures_buying_and_the_spot_selling()
    {
        var history = new SpotHistory { SpotTurnover = 50_000_000m / 48, SpotBuyShare = 0.46m };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Periods[1].ContractNetBuys, Is.EqualTo(18_000_000m));
        Assert.That(spot.Periods[1].SpotNetBuys, Is.EqualTo(-4_000_000m).Within(0.01m));
        Assert.That(spot.Periods[1].Leader, Is.EqualTo(SpotLeader.FuturesBuySpotSells));
    }

    [TestCase(0.6, 0.6, SpotLeader.BothBuy)]
    [TestCase(0.4, 0.4, SpotLeader.BothSell)]
    [TestCase(0.6, 0.4, SpotLeader.FuturesBuySpotSells)]
    [TestCase(0.4, 0.6, SpotLeader.SpotBuysFuturesSells)]
    public void The_word_is_by_the_signs_of_the_two_net_buys(double contractShare, double spotShare, SpotLeader leader)
    {
        decimal Net(double share) => 1000m * ((2 * (decimal)share) - 1);

        Assert.That(GetPairSpotQueryHandler.LeaderOf(Net(contractShare), 1000m, Net(spotShare), 1000m), Is.EqualTo(leader));
    }

    // Scenario «Спот ровный»: net buys under 1 % of the turnover of their market are none, and so is the word.
    [Test]
    public void Net_buys_of_0_3_percent_of_the_turnover_give_no_word()
    {
        Assert.That(GetPairSpotQueryHandler.LeaderOf(5_000_000m, 180_000_000m, 3_000m, 1_000_000m), Is.Null);
        Assert.That(GetPairSpotQueryHandler.LeaderOf(5_000_000m, 180_000_000m, null, 1_000_000m), Is.Null);
    }

    // Scenario «Два контракта».
    [Test]
    public async Task The_open_interest_of_the_coin_is_that_of_its_contracts_in_usdt_and_usdc_with_their_shares()
    {
        var history = new SpotHistory { UsdcInterest = 412_000m };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Interest.Select(contract => (contract.Symbol, contract.Quote, contract.Coins)), Is.EqualTo(new[] { ("SOLUSDT", "USDT", (decimal?)4_784_000m), ("SOLPERP", "USDC", (decimal?)412_000m) }));
        Assert.That(spot.Interest[0].Usd, Is.EqualTo(4_784_000m * 238.42m));
        Assert.That(spot.Interest[1].Usd, Is.EqualTo(412_000m * 238.42m));
        Assert.That(spot.Interest.Select(contract => Math.Round(contract.Share!.Value * 100)), Is.EqualTo(new[] { 92m, 8m }));
    }

    // Scenario «Контракта USDC нет».
    [Test]
    public async Task Without_a_usdc_perpetual_the_open_interest_of_the_coin_is_that_of_the_usdt_contract_without_shares()
    {
        var history = new SpotHistory();
        var catalog = new ChartPairsTests.CountedCatalog("SOLUSDT") { CoinListings = [.. Sol.Where(listing => listing.Quote != "USDC")] };

        PairSpotInternal? spot = await Handler(history, catalog).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Interest.Select(contract => contract.Symbol), Is.EqualTo(new[] { "SOLUSDT" }));
        Assert.That(spot.Interest[0].Share, Is.Null);
        Assert.That(history.Asked, Has.None.StartsWith("oi usdc-sol"));
    }

    // Scenario «Ответ без спота».
    [Test]
    public async Task Without_a_spot_pair_the_spot_is_empty_and_the_open_interest_of_the_coin_comes()
    {
        var history = new SpotHistory();
        var catalog = new ChartPairsTests.CountedCatalog("SOLUSDT") { CoinListings = [.. Sol.Where(listing => listing.Category != "Spot")] };

        PairSpotInternal? spot = await Handler(history, catalog).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.SpotSymbol, Is.Null);
        Assert.That(spot.Basis, Is.Null);
        Assert.That(spot.SpotTurnover, Is.Null);
        Assert.That(spot.Periods.Select(period => period.SpotNetBuys), Has.All.Null);
        Assert.That(spot.Periods.Select(period => period.ContractNetBuys), Has.All.Not.Null);
        Assert.That(spot.Interest, Has.Count.EqualTo(2));
        Assert.That(history.Asked, Has.None.Contains("spot-sol"));
        Assert.That(history.Asked, Has.None.StartsWith("candles SOLUSDT-id 1m"), "review of group 9: the minutes of the contract only serve the basis");
    }

    // Review of group 9: without a spot pair the minutes of the contract are not read, and they keep no answer loading.
    [Test]
    public async Task Without_a_spot_pair_minutes_of_the_contract_that_load_do_not_keep_the_answer_loading()
    {
        var history = new SpotHistory { MinutesLoading = true };
        var catalog = new ChartPairsTests.CountedCatalog("SOLUSDT") { CoinListings = [.. Sol.Where(listing => listing.Category != "Spot")] };

        PairSpotInternal? spot = await Handler(history, catalog).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Loading, Is.False);
    }

    // Review of group 9: the catalog is read under the limit of the page; out of time it is a service that did not answer.
    [Test]
    public async Task A_catalog_that_hangs_ends_at_the_limit_of_the_page_as_a_service_that_did_not_answer()
    {
        var clock = new FakeTimeProvider(Now);
        var catalog = new ChartPairsTests.CountedCatalog("SOLUSDT") { CoinListings = [.. Sol], CoinGate = new TaskCompletionSource() };
        GetPairSpotQueryHandler handler = Handler(new SpotHistory(), catalog, clock);

        Task<PairSpotInternal?> answer = handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);
        for (int wait = 0; wait < 500 && catalog.CoinReads == 0; wait++)
        {
            await Task.Delay(10);
        }

        clock.Advance(PageReads.Limit);

        Assert.That(async () => await answer.WaitAsync(TimeSpan.FromSeconds(10)), Throws.TypeOf<HistoryUnavailableException>());
    }

    [Test]
    public void A_catalog_cut_by_the_timeout_of_its_client_is_a_service_that_did_not_answer()
    {
        var catalog = new ChartPairsTests.CountedCatalog("SOLUSDT") { CoinListings = [.. Sol], CoinFailure = new TaskCanceledException("the client gave up") };

        Assert.That(async () => await Handler(new SpotHistory(), catalog).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None), Throws.TypeOf<HistoryUnavailableException>());
    }

    // Review of group 9: the catalog read is kept 5 minutes for all pairs.
    [Test]
    public async Task The_catalog_is_read_once_for_all_pairs_and_kept_5_minutes()
    {
        var clock = new FakeTimeProvider(Now);
        var catalog = new ChartPairsTests.CountedCatalog("SOLUSDT", "ETHUSDT") { CoinListings = [.. Sol, Perpetual("ETHUSDT", "ETH")] };
        GetPairSpotQueryHandler handler = Handler(new SpotHistory(), catalog, clock);

        await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);
        await handler.Handle(new GetPairSpotQuery("ETHUSDT"), CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(4));
        await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);
        int kept = catalog.CoinReads;
        clock.Advance(TimeSpan.FromMinutes(1));
        await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(kept, Is.EqualTo(1));
        Assert.That(catalog.CoinReads, Is.EqualTo(2));
    }

    // Design.md, decision 6: the answer of the spot is kept 60 seconds.
    [Test]
    public async Task The_answer_is_kept_60_seconds()
    {
        var history = new SpotHistory();
        var clock = new FakeTimeProvider(Now);
        GetPairSpotQueryHandler handler = Handler(history, clock: clock);

        await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);
        int once = history.Asked.Count;
        clock.Advance(TimeSpan.FromSeconds(59));
        await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);
        int still = history.Asked.Count;
        clock.Advance(TimeSpan.FromSeconds(1));
        await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(still, Is.EqualTo(once));
        Assert.That(history.Asked, Has.Count.EqualTo(2 * once));
    }

    // While the candles of the spot load, the rest of the answer comes, and the answer is asked again in seconds.
    [Test]
    public async Task While_the_candles_of_the_spot_load_the_open_interest_comes_and_the_answer_is_kept_briefly()
    {
        var history = new SpotHistory { SpotLoading = true };
        var clock = new FakeTimeProvider(Now);
        GetPairSpotQueryHandler handler = Handler(history, clock: clock);

        PairSpotInternal? first = await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);
        history.SpotLoading = false;
        clock.Advance(AnswerMemory.BriefKeep);
        PairSpotInternal? later = await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(first!.Loading, Is.True);
        Assert.That(first.SpotTurnover, Is.Null);
        Assert.That(first.Interest, Has.Count.EqualTo(2));
        Assert.That(later!.Loading, Is.False);
        Assert.That(later.SpotTurnover, Is.Not.Null);
    }

    [Test]
    public async Task A_pair_outside_the_set_has_no_answer()
    {
        Assert.That(await Handler(new SpotHistory()).Handle(new GetPairSpotQuery("NOSUCHUSDT"), CancellationToken.None), Is.Null);
    }

    // Design.md, decision 12: a share has an empty answer and nothing is asked of the service.
    [Test]
    public async Task A_share_has_an_empty_answer()
    {
        var history = new SpotHistory();
        var catalog = new ChartPairsTests.CountedCatalog("SOLUSDT") { ShareSymbols = ["SBER"] };

        PairSpotInternal? spot = await Handler(history, catalog).Handle(new GetPairSpotQuery("SBER"), CancellationToken.None);

        Assert.That(spot!.SpotSymbol, Is.Null);
        Assert.That(spot.Interest, Is.Empty);
        Assert.That(spot.Periods, Is.Empty);
        Assert.That(history.Asked, Is.Empty);
    }

    // Review of group 9: a contract of 1000 coins has the spot of the coin; its basis is on the price of a coin, the contract
    // divided by 1000, and its open interest in coins of the coin.
    [Test]
    public async Task A_contract_of_1000_pepe_has_the_spot_of_pepe_and_its_basis_on_the_price_of_one_pepe()
    {
        var history = new SpotHistory();
        history.Minutes["1000PEPEUSDT-id"] = [(Minute1436, 0.0102m)];
        history.Minutes["spot-pepe"] = [(Minute1436, 0.0000101m)];
        var catalog = new ChartPairsTests.CountedCatalog("1000PEPEUSDT") { CoinListings = [Perpetual("1000PEPEUSDT", "1000PEPE"), Spot("spot-pepe", "PEPEUSDT", "PEPE")] };

        PairSpotInternal? spot = await Handler(history, catalog, snapshot: Snapshot("1000PEPEUSDT", 0.0102m, 5_000_000_000m)).Handle(new GetPairSpotQuery("1000PEPEUSDT"), CancellationToken.None);

        Assert.That(spot!.SpotSymbol, Is.EqualTo("PEPEUSDT"));
        Assert.That(spot.Coin, Is.EqualTo("PEPE"));
        Assert.That(spot.Basis, Is.EqualTo((0.0102m / 1000 / 0.0000101m) - 1));
        Assert.That(spot.Interest[0].Coins, Is.EqualTo(5_000_000_000m * 1000));
        Assert.That(spot.Interest[0].Usd, Is.EqualTo(5_000_000_000m * 0.0102m));
    }

    // Review of group 9: a spot whose price is more than 20 % off the price of a coin of the contract is no spot of the
    // coin, and that is written as a warning — with a multiplier and without.
    [TestCase("1000PEPEUSDT", "1000PEPE", "PEPEUSDT", "PEPE", 0.0102, 0.00002, TestName = "PEPE at twice the price of a thousandth of the contract")]
    [TestCase("SOLUSDT", "SOL", "SOLUSDT", "SOL", 238.42, 300, TestName = "a spot SOL at 300 against a contract at 238.42")]
    public async Task A_spot_off_the_price_of_the_contract_by_more_than_20_percent_is_no_spot_of_the_coin(string symbol, string coin, string spotSymbol, string spotCoin, double contractPrice, double spotPrice)
    {
        var history = new SpotHistory();
        history.Minutes[$"{symbol}-id"] = [(Minute1436, (decimal)contractPrice)];
        history.Minutes["spot-listed"] = [(Minute1436, (decimal)spotPrice)];
        var catalog = new ChartPairsTests.CountedCatalog(symbol) { CoinListings = [Perpetual(symbol, coin), Spot("spot-listed", spotSymbol, spotCoin)] };
        var log = new ListLogger();

        PairSpotInternal? spot = await Handler(history, catalog, snapshot: Snapshot(symbol, (decimal)contractPrice, 1_000_000m), logger: new ListLogger<GetPairSpotQueryHandler>(log)).Handle(new GetPairSpotQuery(symbol), CancellationToken.None);

        Assert.That(spot!.SpotSymbol, Is.Null);
        Assert.That(spot.Basis, Is.Null);
        Assert.That(spot.SpotTurnover, Is.Null);
        Assert.That(log.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message), Has.One.Contains(symbol).And.Contains(spotSymbol));
    }

    private static CoinListing Perpetual(string symbol, string coin, string quote = "USDT", string? id = null)
    {
        return new CoinListing(id ?? $"{symbol}-listing", symbol, "Linear", "LinearPerpetual", quote, coin);
    }

    private static CoinListing Spot(string id, string symbol, string coin)
    {
        return new CoinListing(id, symbol, "Spot", null, "USDT", coin);
    }

    private static GetPairSpotQueryHandler Handler(SpotHistory history, ChartPairsTests.CountedCatalog? catalog = null, FakeTimeProvider? clock = null, MarketPair? snapshot = null, ILogger<GetPairSpotQueryHandler>? logger = null)
    {
        clock ??= new FakeTimeProvider(Now);
        catalog ??= new ChartPairsTests.CountedCatalog("SOLUSDT") { CoinListings = [.. Sol] };
        var market = new MemoryMarketPairRepository();
        market.ReplaceAsync([snapshot ?? Snapshot()], CancellationToken.None).GetAwaiter().GetResult();
        return new GetPairSpotQueryHandler(new ChartPairs(catalog, clock), catalog, market, history, clock, new AnswerMemory(clock), logger: logger);
    }

    // The snapshot of SOLUSDT the header shows: 3 100 million of turnover over a day, 4 784 000 SOL of open interest at
    // 238.42; the windows of 1, 4 and 24 hours with their turnover and net buys.
    private static MarketPair Snapshot(string symbol, decimal price, decimal interest)
    {
        return Snapshot() with { Symbol = symbol, Price = price, OpenInterest = interest, OpenInterestUsdt = interest * price };
    }

    private static MarketPair Snapshot()
    {
        PairWindow Window(int minutes, decimal turnover, decimal net) => new PairWindow(minutes, 0.01m, turnover, null, 0.5m, null, null) { NetBuys = net };
        return new MarketPair("SOLUSDT", 238.42m, 0.0062m, 0.0185m, 0.0437m, 3_100_000_000m, 4_784_000m, 4_784_000m * 238.42m, 0.000184m, null, Now)
        {
            Windows =
            [
                Window(60, 180_000_000m, 5_000_000m),
                Window(240, 620_000_000m, 18_000_000m),
                Window(1440, 3_100_000_000m, 60_000_000m)
            ]
        };
    }

    // The candles of the service: the minutes of the basis by instrument, 288 candles of 5 minutes of the spot with their
    // turnover and the share of their volume the buyers started, the last point of open interest of the USDC contract.
    private sealed class SpotHistory : IRecentHistory
    {
        public List<string> Asked { get; } = [];

        public Dictionary<string, List<(DateTimeOffset Open, decimal Close)>> Minutes { get; } = [];

        public decimal SpotTurnover { get; init; } = 1_000_000m;

        public decimal SpotBuyShare { get; init; } = 0.5m;

        public DateTimeOffset? BuyKnownSince { get; init; }

        public bool SpotLoading { get; set; }

        public bool MinutesLoading { get; init; }

        public decimal UsdcInterest { get; init; } = 412_000m;

        public Task<RecentRead<HistoryCandle>> Candles(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation)
        {
            lock (Asked)
            {
                Asked.Add($"candles {instrumentId} {interval.TotalMinutes}m {limit}");
            }

            if (interval == TimeSpan.FromMinutes(1))
            {
                if (MinutesLoading)
                {
                    return Task.FromResult(RecentRead<HistoryCandle>.StillLoading);
                }

                List<HistoryCandle> minutes = [.. Minutes.GetValueOrDefault(instrumentId, []).Where(minute => minute.Open + interval <= before).Select(minute => Candle(minute.Open, minute.Close, 10, 5))];
                return Task.FromResult(new RecentRead<HistoryCandle>(false, minutes));
            }

            if (SpotLoading)
            {
                return Task.FromResult(RecentRead<HistoryCandle>.StillLoading);
            }

            var end = new DateTimeOffset(before.UtcTicks - (before.UtcTicks % interval.Ticks), TimeSpan.Zero);
            List<HistoryCandle> candles = [];
            for (int back = limit; back >= 1; back--)
            {
                DateTimeOffset open = end - (back * interval);
                decimal volume = SpotTurnover / 238.20m;
                decimal? buy = BuyKnownSince is { } since && open < since ? null : volume * SpotBuyShare;
                candles.Add(Candle(open, 238.20m, volume, buy) with { Turnover = Text(SpotTurnover) });
            }

            return Task.FromResult(new RecentRead<HistoryCandle>(false, candles));
        }

        public Task<RecentRead<OpenInterestPoint>> OpenInterest(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation, IReadSteps? steps = null)
        {
            lock (Asked)
            {
                Asked.Add($"oi {instrumentId}");
            }

            return Task.FromResult(new RecentRead<OpenInterestPoint>(false, [new OpenInterestPoint(Now - FiveMinutes, UsdcInterest)]));
        }

        public Task<RecentRead<HistoryCandle>> ShareCandles(string instrumentId, TradingCalendar calendar, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation)
        {
            throw new NotSupportedException();
        }

        public Task<RecentRead<HistoryPayment>> Funding(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
        {
            throw new NotSupportedException();
        }

        public Task<RecentRead<OpenInterestPoint>> OpenInterestPoints(string instrumentId, TimeSpan interval, DateTimeOffset before, int count, CancellationToken cancellation, IReadSteps? steps = null)
        {
            throw new NotSupportedException();
        }

        public Task<RecentRead<LongShortPoint>> LongShortPoints(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
        {
            throw new NotSupportedException();
        }

        private static HistoryCandle Candle(DateTimeOffset open, decimal close, decimal volume, decimal? buy)
        {
            return new HistoryCandle(open, Text(close), Text(close), Text(close), Text(close), Text(volume), Text(volume * close), buy is { } bought ? Text(bought) : null);
        }

        private static string Text(decimal value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
