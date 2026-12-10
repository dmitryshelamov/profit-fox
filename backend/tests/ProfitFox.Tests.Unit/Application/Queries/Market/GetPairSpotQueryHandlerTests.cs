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
///     Change redesign-pair-page, tasks 9.3 and 11.16: the tab «Спот и монета» of a pair (spec pair-spot) — the basis on the
///     last common closed minute, the turnovers of 24 hours, the net buys of the contract and of the spot over eleven periods
///     from 5 minutes to a year, counted from the candles of both markets, with their changes to the period before and the
///     word of who leads the price, the open interest of the coin over its contracts in USDT and USDC — and the answer kept 60
///     seconds (design.md, decisions 6 and 13).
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

    // Scenarios «Сутки» and «Одиннадцать периодов»: on the contract the buyers started 1 580 of 3 100 million over a day —
    // +60 million; both markets are counted from their candles (design.md, decision 13).
    [Test]
    public async Task The_net_buys_of_both_markets_are_counted_from_their_candles_over_eleven_periods()
    {
        // On the spot the buyers start 60 % of the volume of every candle: the net buys are 20 % of the turnover.
        var history = new SpotHistory { SpotTurnover = 1_000_000m, SpotBuyShare = 0.6m, ContractBuyShare = 0.5m + (60m / 6200m) };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Periods.Select(period => period.Minutes), Is.EqualTo(new[] { 5, 15, 60, 240, 720, 1440, 4320, 10080, 43200, 129600, 525600 }));
        Assert.That(spot.Periods[5].ContractNetBuys, Is.EqualTo(60_000_000m).Within(1m));
        Assert.That(spot.Periods.Select(period => period.SpotNetBuys), Is.EqualTo(new decimal?[] { 1, 3, 12, 48, 144, 288, 864, 2016, 8640, 25920, 105120 }.Select(fives => fives * 200_000m)).Within(0.01m));
        Assert.That(spot.Periods.Select(period => period.SpotChange), Has.All.EqualTo(0m), "the same buys as the period before");
    }

    // The reads of each market: 1m for the minutes and the hour, 5m for 4 to 24 hours, 1h for 3 and 7 days, 4h for 30 days,
    // 1d for 90 days and the year and 1d for the year before it.
    [Test]
    public async Task Each_market_is_read_by_six_reads_of_candles()
    {
        var history = new SpotHistory();

        await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        var day = new DateTimeOffset(Now.Date, TimeSpan.Zero);
        foreach (string id in new[] { "SOLUSDT-id", "spot-sol" })
        {
            Assert.That(history.Reads.Where(read => read.Id == id).Select(read => (read.Interval, read.Limit)), Is.EquivalentTo(new[]
            {
                (TimeSpan.FromMinutes(1), 120), (FiveMinutes, 576), (TimeSpan.FromHours(1), 336), (TimeSpan.FromHours(4), 360), (TimeSpan.FromDays(1), 365), (TimeSpan.FromDays(1), 365)
            }), id);
            Assert.That(history.Reads.Where(read => read.Id == id && read.Interval == TimeSpan.FromDays(1)).Select(read => read.Before), Is.EquivalentTo(new[] { Now, day.AddDays(-365) }), id);
        }
    }

    // Scenario «Час к прошлому часу»: +28.8 million after +15.65 million is +84 %.
    [Test]
    public async Task The_change_is_that_to_the_net_buys_of_the_period_before()
    {
        DateTimeOffset hour = new DateTimeOffset(Now.UtcTicks - (Now.UtcTicks % TimeSpan.TicksPerMinute), TimeSpan.Zero).AddHours(-1);
        var history = new SpotHistory
        {
            ContractTurnover = 5_000_000m,
            BuyShareOf = (id, open) => id == "SOLUSDT-id" ? open >= hour ? 0.74m : 0.5m + (15.65m / 120m) : 0.5m
        };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        SpotPeriodInternal oneHour = spot!.Periods[2];
        Assert.That(oneHour.ContractNetBuys, Is.EqualTo(28_800_000m).Within(1m));
        Assert.That(oneHour.ContractChange, Is.EqualTo((28.8m - 15.65m) / 15.65m).Within(0.000001m));
        Assert.That(Math.Round(oneHour.ContractChange!.Value * 100), Is.EqualTo(84m));
    }

    // Scenario «Прошлый период в минусе»: +5 million after −10 million is +150 %.
    [Test]
    public async Task A_change_to_a_negative_period_is_by_its_size()
    {
        var end = new DateTimeOffset(Now.UtcTicks - (Now.UtcTicks % FiveMinutes.Ticks), TimeSpan.Zero);
        var history = new SpotHistory
        {
            SpotTurnover = 1_000_000m,
            BuyShareOf = (id, open) => id == "spot-sol" ? open >= end.AddHours(-4) ? 0.5m + (5m / 96m) : open >= end.AddHours(-8) ? 0.5m - (10m / 96m) : 0.5m : 0.5m
        };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Periods[3].SpotNetBuys, Is.EqualTo(5_000_000m).Within(1m));
        Assert.That(spot.Periods[3].SpotChange, Is.EqualTo(1.5m).Within(0.000001m));
    }

    [Test]
    public async Task A_period_before_of_zero_gives_no_change()
    {
        var history = new SpotHistory { BuyShareOf = (_, _) => 0.5m };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Periods.Select(period => (period.ContractChange, period.SpotChange)), Has.All.EqualTo(((decimal?)null, (decimal?)null)));
        Assert.That(spot.Periods.Select(period => period.SpotNetBuys), Has.All.EqualTo(0m));
    }

    // Scenario «Прошлый период пуст»: the year before told its buys for 35 of its days — no change, the year shown.
    [Test]
    public async Task A_period_before_short_of_its_buys_gives_no_change_and_the_period_is_shown()
    {
        var history = new SpotHistory { SpotBuyShare = 0.6m, BuyKnownSince = Now.AddDays(-400) };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        SpotPeriodInternal year = spot!.Periods[^1];
        Assert.That(year.SpotNetBuys, Is.Not.Null);
        Assert.That(year.SpotChange, Is.Null);
        Assert.That(spot.Periods[^2].SpotChange, Is.EqualTo(0m), "90 days and the 90 before told their buys");
    }

    // Spec «Изменение чистых покупок»: the rule of 90 % holds for every period alone.
    // Change redesign-pair-page, group 12: a candle bigger than a minute whose buys are unknown for some of its minutes
    // (SOLUSDT, the hour of 2026-12-04 13:00: buyVolume null, 809 849.7 of 1 039 392.6 known) counts its known part — its
    // price times twice the known buys less the known volume —, not scaled up to the whole candle.
    [Test]
    public async Task A_candle_bigger_than_a_minute_counts_the_part_of_its_volume_whose_buys_are_known()
    {
        var history = new SpotHistory { SpotTurnover = 1_000_000m, SpotBuyShare = 0.6m, KnownShare = 0.95m };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        decimal[] fives = [1, 3, 12, 48, 144, 288, 864, 2016, 8640, 25920, 105120];
        Assert.That(spot!.Periods.Take(3).Select(period => period.SpotNetBuys), Is.EqualTo(fives.Take(3).Select(five => (decimal?)(five * 200_000m))).Within(0.01m), "the minutes are known whole");
        Assert.That(spot.Periods.Skip(3).Select(period => period.SpotNetBuys), Is.EqualTo(fives.Skip(3).Select(five => (decimal?)(five * 190_000m))).Within(0.01m), "95 % of the volume, 20 % of it net bought");
    }

    // Group 12: the rule of 90 % holds for the known volume summed over the candles of the period.
    [Test]
    public async Task Candles_with_85_percent_of_their_volume_known_give_an_empty_value()
    {
        var history = new SpotHistory { SpotBuyShare = 0.6m, KnownShare = 0.85m };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Periods.Take(3).Select(period => period.SpotNetBuys), Has.All.Not.Null);
        Assert.That(spot.Periods.Skip(3).Select(period => period.SpotNetBuys), Has.All.Null);
    }

    // Group 12 (design.md): a service older than v24 tells no sided volumes — the net buys are empty, not zero buys, even
    // where the whole candle has its buy volume.
    [Test]
    public async Task Candles_without_the_sided_volumes_give_empty_net_buys_not_zero()
    {
        var history = new SpotHistory { SpotBuyShare = 0.6m, WithoutSided = true };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Periods.Select(period => period.SpotNetBuys), Has.All.Null);
        Assert.That(spot.Periods.Select(period => period.ContractNetBuys), Has.All.Null);
        Assert.That(spot.SpotTurnover, Is.Not.Null, "the turnover does not need the buys");
    }

    [Test]
    public async Task The_rule_of_90_percent_holds_for_every_period_alone()
    {
        var history = new SpotHistory { SpotBuyShare = 0.6m, BuyKnownSince = Now - TimeSpan.FromHours(6) };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Periods.Take(4).Select(period => period.SpotNetBuys), Has.All.Not.Null);
        Assert.That(spot.Periods.Take(3).Select(period => period.SpotChange), Has.All.EqualTo(0m));
        Assert.That(spot.Periods[3].SpotChange, Is.Null, "the 4 hours before end 8 hours ago");
        Assert.That(spot.Periods.Skip(4).Select(period => period.SpotNetBuys), Has.All.Null);
    }

    // Review of group 11: a read that fails or runs out of time leaves dashes in its own cells and a partial answer, kept
    // briefly; the rest of the tab comes, not a failure of the whole tab.
    [TestCase(true)]
    [TestCase(false)]
    public async Task A_read_that_fails_leaves_dashes_in_its_cells_and_a_partial_answer(bool fails)
    {
        var history = new SpotHistory { SpotBuyShare = 0.6m, FailHours = fails, HoursLoading = !fails };
        var clock = new FakeTimeProvider(Now);
        GetPairSpotQueryHandler handler = Handler(history, clock: clock);

        PairSpotInternal? spot = await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Loading, Is.True, "a partial answer");
        Assert.That(spot.Periods.Where(period => period.Minutes is 4320 or 10080).Select(period => (period.ContractNetBuys, period.SpotNetBuys)), Has.All.EqualTo(((decimal?)null, (decimal?)null)));
        Assert.That(spot.Periods.Where(period => period.Minutes is not (4320 or 10080)).Select(period => period.SpotNetBuys), Has.All.Not.Null);
        Assert.That(spot.SpotTurnover, Is.Not.Null);
        int asked = history.Reads.Count;
        clock.Advance(AnswerMemory.BriefKeep);
        await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);
        Assert.That(history.Reads, Has.Count.GreaterThan(asked), "asked again in seconds");
    }

    // Review of group 11, scenarios «Спот моложе периода» and «Прошлый период не покрыт»: candles that cover less than 90 %
    // of the length of a period give a dash, each market apart.
    [Test]
    public async Task A_period_its_candles_cover_less_than_90_percent_of_is_a_dash()
    {
        var history = new SpotHistory { SpotBuyShare = 0.6m, SpotSince = Now.AddDays(-10) };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        SpotPeriodInternal Period(int minutes) => spot!.Periods.Single(period => period.Minutes == minutes);
        Assert.That(Period(10080).SpotNetBuys, Is.Not.Null);
        Assert.That(Period(10080).SpotChange, Is.Null, "the 7 days before are covered for 3 days");
        Assert.That(new[] { 43200, 129600, 525600 }.Select(minutes => Period(minutes).SpotNetBuys), Has.All.Null);
        Assert.That(spot!.Periods.Select(period => period.ContractNetBuys), Has.All.Not.Null);
    }

    // Closing review of group 11: the service tells as covered the whole window it synced, from before the listing of a young
    // pair (CLEARUSDT on 2026-12-10: 20 daily candles, covered a year) — the coverage counts from the first candle.
    [Test]
    public async Task A_young_spot_is_covered_from_its_first_candle_whatever_the_service_says()
    {
        var history = new SpotHistory { SpotBuyShare = 0.6m, SpotSince = Now.AddDays(-10), CoverWhole = true };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        SpotPeriodInternal Period(int minutes) => spot!.Periods.Single(period => period.Minutes == minutes);
        Assert.That(Period(10080).SpotNetBuys, Is.Not.Null);
        Assert.That(Period(10080).SpotChange, Is.Null);
        Assert.That(new[] { 43200, 129600, 525600 }.Select(minutes => Period(minutes).SpotNetBuys), Has.All.Null);
        Assert.That(spot!.Periods.Select(period => period.ContractNetBuys), Has.All.Not.Null);
    }

    // Closing review of group 11: a read kept from a minute before ends a minute earlier than the periods of now — it is not
    // kept past the end of its candle, or «5 минут» would hold 4 minutes and «15 минут» 14.
    [Test]
    public async Task A_read_kept_from_a_minute_before_is_read_again_when_its_candle_closed()
    {
        var history = new SpotHistory { SpotBuyShare = 0.6m, FailHours = true };
        var clock = new FakeTimeProvider(Now);
        GetPairSpotQueryHandler handler = Handler(history, clock: clock);

        await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);
        history.FailHours = false;
        clock.Advance(TimeSpan.FromSeconds(56));
        PairSpotInternal? later = await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(later!.Periods[0].SpotNetBuys, Is.EqualTo(5 * 40_000m).Within(0.01m), "five minutes of 200 000 bought by 60 %");
        Assert.That(later.Periods[1].SpotChange, Is.EqualTo(0m), "15 minutes against 15");
    }

    // Review of group 11, scenario «Прошлый период около нуля»: a period before under 1 % of its turnover gives no change.
    [Test]
    public async Task A_period_before_under_1_percent_of_its_turnover_gives_no_change()
    {
        DateTimeOffset hour = new DateTimeOffset(Now.UtcTicks - (Now.UtcTicks % TimeSpan.TicksPerMinute), TimeSpan.Zero).AddHours(-1);
        var history = new SpotHistory
        {
            ContractTurnover = 500_000_000m / 12,
            BuyShareOf = (id, open) => id == "SOLUSDT-id" ? open >= hour ? 0.505m : 0.5m + (1_000m / 1_000_000_000m) : 0.5m
        };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Periods[2].ContractNetBuys, Is.EqualTo(5_000_000m).Within(1m));
        Assert.That(spot.Periods[2].ContractChange, Is.Null);
    }

    // Review of group 11, scenario «Повтор только несостоявшегося»: the reads that came are kept, each on its own.
    [Test]
    public async Task A_partial_answer_asks_again_only_the_read_that_failed()
    {
        var history = new SpotHistory { FailHours = true };
        var clock = new FakeTimeProvider(Now);
        GetPairSpotQueryHandler handler = Handler(history, clock: clock);

        await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);
        int before = history.Reads.Count;
        history.FailHours = false;
        clock.Advance(AnswerMemory.BriefKeep);
        PairSpotInternal? later = await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(history.Reads.Skip(before).Select(read => (read.Id, read.Interval)), Is.EquivalentTo(new[] { ("SOLUSDT-id", TimeSpan.FromHours(1)), ("spot-sol", TimeSpan.FromHours(1)) }));
        Assert.That(later!.Loading, Is.False);
        Assert.That(later.Periods.Select(period => period.SpotNetBuys), Has.All.Not.Null);
    }

    // Review of group 11: a daily read of the first 2 minutes of a UTC day is kept 60 seconds — the candle of yesterday may
    // still be written —, one after them to the end of the day.
    [Test]
    public async Task A_daily_read_of_the_first_2_minutes_of_a_day_is_kept_60_seconds()
    {
        var history = new SpotHistory();
        DateTimeOffset midnight = new DateTimeOffset(Now.Date, TimeSpan.Zero).AddDays(1);
        var clock = new FakeTimeProvider(midnight.AddMinutes(1));
        GetPairSpotQueryHandler handler = Handler(history, clock: clock);
        int Days() => history.Reads.Count(read => read.Interval == TimeSpan.FromDays(1));

        await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(61));
        await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);
        int early = Days();
        clock.Advance(TimeSpan.FromMinutes(5));
        await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(early, Is.EqualTo(8), "the read of 00:01 is read again after a minute");
        Assert.That(Days(), Is.EqualTo(8), "the read of 00:02 and later is kept to the end of the day");
    }

    // Design.md, decision 13: the daily reads are kept until the day changes, the closed days not changing.
    [Test]
    public async Task The_daily_reads_are_kept_until_the_day_changes()
    {
        var history = new SpotHistory();
        var clock = new FakeTimeProvider(Now);
        GetPairSpotQueryHandler handler = Handler(history, clock: clock);
        int Days() => history.Reads.Count(read => read.Interval == TimeSpan.FromDays(1));

        await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);
        clock.Advance(TimeSpan.FromHours(2));
        await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);
        int sameDay = Days();
        clock.Advance(TimeSpan.FromHours(8));
        await handler.Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(sameDay, Is.EqualTo(4));
        Assert.That(Days(), Is.EqualTo(8));
        Assert.That(history.Reads.Count(read => read.Interval == FiveMinutes), Is.EqualTo(6), "the other reads every answer");
    }

    // Scenario «Покупки неизвестны».
    [Test]
    public async Task Without_the_buy_volume_of_the_spot_older_than_6_hours_the_net_buys_of_24_hours_are_empty()
    {
        var history = new SpotHistory { SpotTurnover = 1_000_000m, SpotBuyShare = 0.6m, BuyKnownSince = Now - TimeSpan.FromHours(6) };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Periods[2].SpotNetBuys, Is.Not.Null);
        Assert.That(spot.Periods[3].SpotNetBuys, Is.Not.Null);
        Assert.That(spot.Periods[5].SpotNetBuys, Is.Null);
    }

    // Scenario «Рост на фьючерсе»: over 4 hours the contract +18 million of 620, the spot −4 million of 50.
    [Test]
    public async Task Buys_of_the_contract_and_sales_of_the_spot_are_the_futures_buying_and_the_spot_selling()
    {
        var history = new SpotHistory { SpotTurnover = 50_000_000m / 48, SpotBuyShare = 0.46m, ContractTurnover = 620_000_000m / 48, ContractBuyShare = 0.5m + (18m / 1240m) };

        PairSpotInternal? spot = await Handler(history).Handle(new GetPairSpotQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(spot!.Periods[3].ContractNetBuys, Is.EqualTo(18_000_000m).Within(1m));
        Assert.That(spot.Periods[3].SpotNetBuys, Is.EqualTo(-4_000_000m).Within(0.01m));
        Assert.That(spot.Periods[3].Leader, Is.EqualTo(SpotLeader.FuturesBuySpotSells));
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
        Assert.That(spot.Periods.Select(period => (period.ContractNetBuys, period.SpotNetBuys)), Has.All.EqualTo(((decimal?)null, (decimal?)null)));
        Assert.That(spot.Interest, Has.Count.EqualTo(2));
        Assert.That(history.Asked, Has.None.Contains("spot-sol"));
        Assert.That(history.Asked, Has.None.StartsWith("candles"), "without a spot pair the table is not shown: no candles are read");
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
        // The daily reads of both markets are kept for the day (decision 13).
        Assert.That(history.Asked, Has.Count.EqualTo((2 * once) - 4));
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

        public List<(string Id, TimeSpan Interval, DateTimeOffset Before, int Limit)> Reads { get; } = [];

        public decimal ContractTurnover { get; init; } = 3_100_000_000m / 288;

        public decimal ContractBuyShare { get; init; } = 0.5m;

        public Func<string, DateTimeOffset, decimal>? BuyShareOf { get; init; }

        // The hourly reads fail as a service that did not answer, or stay loading.
        public bool FailHours { get; set; }

        // The spot has no candles before this time: a young spot pair.
        public DateTimeOffset? SpotSince { get; init; }

        // The service tells the whole window read as covered, as the real one does for a young pair.
        public bool CoverWhole { get; init; }

        public bool HoursLoading { get; init; }

        public Dictionary<string, List<(DateTimeOffset Open, decimal Close)>> Minutes { get; } = [];

        public decimal SpotTurnover { get; init; } = 1_000_000m;

        public decimal SpotBuyShare { get; init; } = 0.5m;

        public DateTimeOffset? BuyKnownSince { get; init; }

        // The share of the volume of a candle bigger than a minute whose buys are known: under 1 the candle has no buy volume
        // and tells its known part in the sided volumes (market-data v24).
        public decimal KnownShare { get; init; } = 1;

        // The candles come without the sided volumes, as from a service older than v24.
        public bool WithoutSided { get; init; }

        public bool SpotLoading { get; set; }

        public bool MinutesLoading { get; init; }

        public decimal UsdcInterest { get; init; } = 412_000m;

        public Task<RecentRead<HistoryCandle>> Candles(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation)
        {
            lock (Asked)
            {
                Asked.Add($"candles {instrumentId} {interval.TotalMinutes}m {limit}");
                Reads.Add((instrumentId, interval, before, limit));
            }

            if (interval == TimeSpan.FromHours(1) && FailHours)
            {
                throw new HistoryUnavailableException("the fake service failed");
            }

            if (interval == TimeSpan.FromHours(1) && HoursLoading)
            {
                return Task.FromResult(RecentRead<HistoryCandle>.StillLoading);
            }

            if (interval == TimeSpan.FromMinutes(1) && MinutesLoading)
            {
                return Task.FromResult(RecentRead<HistoryCandle>.StillLoading);
            }

            if (interval == TimeSpan.FromMinutes(1) && Minutes.TryGetValue(instrumentId, out List<(DateTimeOffset Open, decimal Close)>? told))
            {
                List<HistoryCandle> minutes = [.. told.Where(minute => minute.Open + interval <= before).Select(minute => Candle(minute.Open, minute.Close, 10, 5))];
                return Task.FromResult(new RecentRead<HistoryCandle>(false, minutes));
            }

            if (interval != TimeSpan.FromMinutes(1) && SpotLoading)
            {
                return Task.FromResult(RecentRead<HistoryCandle>.StillLoading);
            }

            // The candles of either market: the spot at 238.20, the contract at 238.42; the turnover of 5 minutes spread by
            // the length of the candle; the buy volume of the spot unknown before BuyKnownSince.
            bool spot = instrumentId.StartsWith("spot-", StringComparison.Ordinal);
            decimal price = spot ? 238.20m : 238.42m;
            decimal turnover = (spot ? SpotTurnover : ContractTurnover) * (decimal)(interval / FiveMinutes);
            var end = new DateTimeOffset(before.UtcTicks - (before.UtcTicks % interval.Ticks), TimeSpan.Zero);
            List<HistoryCandle> candles = [];
            for (int back = limit; back >= 1; back--)
            {
                DateTimeOffset open = end - (back * interval);
                if (spot && SpotSince is { } listed && open < listed)
                {
                    continue;
                }

                decimal volume = turnover / price;
                decimal share = BuyShareOf?.Invoke(instrumentId, open) ?? (spot ? SpotBuyShare : ContractBuyShare);
                decimal? buy = spot && BuyKnownSince is { } since && open < since ? null : volume * share;
                if (interval > TimeSpan.FromMinutes(1) && KnownShare < 1 && buy is not null)
                {
                    candles.Add(Candle(open, price, volume, null) with { Turnover = Text(turnover), SidedVolume = Text(volume * KnownShare), SidedBuyVolume = Text(volume * KnownShare * share) });
                    continue;
                }

                candles.Add(Candle(open, price, volume, buy) with { Turnover = Text(turnover) });
            }

            var read = new RecentRead<HistoryCandle>(false, candles);
            return Task.FromResult(CoverWhole ? read with { Coverage = [new TimeRange(end - (limit * interval), end)] } : read);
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

        // A candle as the service tells it: a known buy volume is that of all its minutes, an unknown one of none of them.
        private HistoryCandle Candle(DateTimeOffset open, decimal close, decimal volume, decimal? buy)
        {
            var candle = new HistoryCandle(open, Text(close), Text(close), Text(close), Text(close), Text(volume), Text(volume * close), buy is { } bought ? Text(bought) : null);
            return WithoutSided ? candle : candle with { SidedVolume = buy is null ? "0" : Text(volume), SidedBuyVolume = buy is { } known ? Text(known) : "0" };
        }

        private static string Text(decimal value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
