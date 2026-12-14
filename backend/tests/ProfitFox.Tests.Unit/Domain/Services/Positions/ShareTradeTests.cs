using System.Globalization;

using ProfitFox.Domain.Services.Positions;
using ProfitFox.Domain.Services.Runs;
using ProfitFox.Domain.ValueObjects.Backtests;
using ProfitFox.Domain.ValueObjects.Execution;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Positions;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

namespace ProfitFox.Tests.Unit.Domain.Services.Positions;

/// <summary>
///     Change add-moex-shares, group 5: spec trade-plan-outcome «Срок сделки в торговом времени», «Заявка на свече конца
///     торгов», «Шорт по акции» and «Издержки сделки по акции» — the trade of a share counted by the trading calendar on its
///     minutes of the main session, its refusals and its fee of a night.
/// </summary>
public sealed class ShareTradeTests
{
    // Monday 2026-11-30 to Sunday 2026-12-13.
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);

    private static readonly TradingCalendar Calendar = Calendar(Monday, Monday.AddDays(14));

    private static readonly TradeCosts Shares = TradeCosts.For(Exchange.TInvest, ShareCosts.Default);

    private static readonly TradeCosts Free = new TradeCosts(TakerFee: 0, Slippage: 0, Funding: false, MakerFee: 0);

    [Test]
    public void A_horizon_of_4h_from_18_00_ends_at_13_05_of_the_next_day_at_the_close_of_its_last_traded_minute()
    {
        MinutePath path = Path(Msk(Monday, 17), Msk(Monday.AddDays(1), 14), open => 300m, quietFrom: Msk(Monday.AddDays(1), 13));

        CycleOutcome outcome = CycleRun.Simulate(path, Msk(Monday, 18), new TradePlan(TradeSide.Long, TimeSpan.FromHours(4)), Free, 100, calendar: Calendar);

        Assert.That(outcome.Status, Is.EqualTo(TradeStatus.Ok));
        Assert.That(outcome.ExitReason, Is.EqualTo(CycleExit.Time));
        Assert.That(outcome.Fills[^1].Moment, Is.EqualTo(Msk(Monday.AddDays(1), 13, 5)));
        Assert.That(outcome.Fills[^1].Price, Is.EqualTo(300.1 + 59 * 0.001).Within(1e-9), "the close of 12:59, the last minute with trades before 13:05");
    }

    [Test]
    public void An_event_at_18_45_with_no_trades_to_the_end_of_the_day_enters_at_10_00_of_the_next_day()
    {
        MinutePath path = Path(Msk(Monday, 18), Msk(Monday.AddDays(1), 14), open => 300m, quietFrom: Msk(Monday, 18, 45), quietUntil: Msk(Monday.AddDays(1), 10));

        CycleOutcome outcome = CycleRun.Simulate(path, Msk(Monday, 18, 45), new TradePlan(TradeSide.Long, TimeSpan.FromHours(1)), Shares, 100, calendar: Calendar);

        Assert.That(outcome.Fills[0].Moment, Is.EqualTo(Msk(Monday.AddDays(1), 10)));
        Assert.That(outcome.Fills[0].Price, Is.EqualTo(300 * (1 + Shares.Slippage)).Within(1e-9), "its open with the slippage");
    }

    // Second round, finding 8: the entry of a share needs a minute of continuous trading; the closing auction is no entry.
    [Test]
    public void An_event_at_18_30_without_a_trade_to_the_closing_auction_enters_at_10_00_of_the_next_day_and_not_at_18_59()
    {
        DateTimeOffset tuesday = Msk(Monday.AddDays(1), 10);
        MinutePath path = Path(Msk(Monday, 18), Msk(Monday.AddDays(1), 14), open => open >= tuesday ? 310m : 300m, quietFrom: Msk(Monday, 18, 30), quietUntil: Msk(Monday, 18, 59));

        CycleOutcome outcome = CycleRun.Simulate(path, Msk(Monday, 18, 30), new TradePlan(TradeSide.Long, TimeSpan.FromHours(1)), Shares, 100, calendar: Calendar);

        Assert.That(outcome.Status, Is.EqualTo(TradeStatus.Ok));
        Assert.That(outcome.Fills[0].Moment, Is.EqualTo(tuesday), "not the minute 18:59 of the closing auction");
        Assert.That(outcome.Fills[0].Price, Is.EqualTo(310 * (1 + Shares.Slippage)).Within(1e-9));
    }

    [Test]
    public void An_event_with_trades_only_in_the_closing_auction_within_its_horizon_gives_no_trade()
    {
        // The horizon of 30 minutes from 18:30 ends at 10:05 of Tuesday; the only trade in it is the minute 18:59.
        DateTimeOffset auction = Msk(Monday, 18, 59);
        MinutePath path = Path(Msk(Monday, 18), Msk(Monday.AddDays(1), 14), open => 300m, quiet: open => open >= Msk(Monday, 18, 30) && open != auction && open < Msk(Monday.AddDays(1), 10, 5));

        CycleOutcome outcome = CycleRun.Simulate(path, Msk(Monday, 18, 30), new TradePlan(TradeSide.Long, TimeSpan.FromMinutes(30)), Shares, 100, calendar: Calendar);

        Assert.That(outcome.Status, Is.EqualTo(TradeStatus.NoTrade));
    }

    // Second round, finding 8: a deadline exit takes no price of the session before over the night.
    [Test]
    public void A_deadline_at_10_05_without_a_trade_that_morning_exits_at_the_open_of_the_first_trade_after_it()
    {
        DateTimeOffset tuesday = Msk(Monday.AddDays(1), 10);
        MinutePath path = Path(Msk(Monday, 17), Msk(Monday.AddDays(1), 14), open => open >= tuesday ? 310m : 300m, quietFrom: tuesday, quietUntil: Msk(Monday.AddDays(1), 10, 20));
        var plan = new TradePlan(TradeSide.Long, TimeSpan.FromMinutes(60));

        CycleOutcome outcome = CycleRun.Simulate(path, Msk(Monday, 18), plan, Shares, 100, calendar: Calendar);
        TradeExit exit = CycleRun.Exit(path, Msk(Monday, 18), plan, Shares, Calendar);

        Assert.That(outcome.ExitReason, Is.EqualTo(CycleExit.Time));
        Assert.That(outcome.Fills[^1].Moment, Is.EqualTo(Msk(Monday.AddDays(1), 10, 20)), "not the close of 18:59 of Monday");
        Assert.That(outcome.Fills[^1].Price, Is.EqualTo(310 * (1 - Shares.Slippage)).Within(1e-9), "its open less the slippage");
        Assert.That(exit.Time, Is.EqualTo(Msk(Monday.AddDays(1), 10, 20)));
    }

    [Test]
    public void A_deadline_after_a_trade_of_its_morning_exits_at_the_close_of_the_last_one_before_it()
    {
        DateTimeOffset tuesday = Msk(Monday.AddDays(1), 10);
        MinutePath path = Path(Msk(Monday, 17), Msk(Monday.AddDays(1), 14), open => open >= tuesday ? 310m : 300m, quietFrom: Msk(Monday.AddDays(1), 10, 2), quietUntil: Msk(Monday.AddDays(1), 10, 20));

        CycleOutcome outcome = CycleRun.Simulate(path, Msk(Monday, 18), new TradePlan(TradeSide.Long, TimeSpan.FromMinutes(60)), Free, 100, calendar: Calendar);

        Assert.That(outcome.Fills[^1].Moment, Is.EqualTo(Msk(Monday.AddDays(1), 10, 5)));
        Assert.That(outcome.Fills[^1].Price, Is.EqualTo(310.1 + 0.001).Within(1e-9), "the close of 10:01");
    }

    [Test]
    public void A_deadline_in_a_session_without_a_trade_gives_no_trade()
    {
        MinutePath path = Path(Msk(Monday, 17), Msk(Monday.AddDays(2), 14), open => 300m, quietFrom: Msk(Monday.AddDays(1), 0), quietUntil: Msk(Monday.AddDays(2), 0));

        CycleOutcome outcome = CycleRun.Simulate(path, Msk(Monday, 18), new TradePlan(TradeSide.Long, TimeSpan.FromMinutes(60)), Shares, 100, calendar: Calendar);

        Assert.That(outcome.Status, Is.EqualTo(TradeStatus.NoTrade));
    }

    [Test]
    public void A_deadline_whose_first_trade_after_it_is_past_the_path_is_left_out_on_coverage()
    {
        MinutePath path = Path(Msk(Monday, 17), Msk(Monday.AddDays(1), 10, 10), open => 300m, quietFrom: Msk(Monday.AddDays(1), 10));

        CycleOutcome outcome = CycleRun.Simulate(path, Msk(Monday, 18), new TradePlan(TradeSide.Long, TimeSpan.FromMinutes(60)), Shares, 100, calendar: Calendar);

        Assert.That(outcome.Status, Is.EqualTo(TradeStatus.Coverage));
    }

    [Test]
    public void The_minutes_a_trade_of_a_share_may_read_reach_the_end_of_the_session_of_its_deadline()
    {
        var venue = new TradeVenue(Calendar);

        Assert.That(venue.PathEnd(Msk(Monday, 18), TimeSpan.FromMinutes(60)), Is.EqualTo(Msk(Monday.AddDays(1), 19)));
        Assert.That(TradeVenue.Bybit.PathEnd(Msk(Monday, 18), TimeSpan.FromMinutes(60)), Is.EqualTo(Msk(Monday, 19)));
    }

    [Test]
    public void A_gap_past_the_stop_at_the_open_leaves_at_the_open_less_the_slippage()
    {
        DateTimeOffset nextOpen = Msk(Monday.AddDays(1), 10);
        MinutePath path = Path(Msk(Monday, 18), Msk(Monday.AddDays(1), 14), open => open >= nextOpen ? 290m : 300m);

        CycleOutcome outcome = CycleRun.Simulate(path, Msk(Monday, 18), new TradePlan(TradeSide.Long, TimeSpan.FromHours(4), stop: 0.02), Shares, 100, calendar: Calendar);

        Assert.That(outcome.ExitReason, Is.EqualTo(CycleExit.Stop));
        Assert.That(outcome.Fills[^1].Moment, Is.EqualTo(nextOpen));
        Assert.That(outcome.Fills[^1].Price, Is.EqualTo(290 * (1 - Shares.Slippage)).Within(1e-9));
    }

    [Test]
    public void A_stop_passed_in_the_closing_auction_leaves_at_the_stop_at_18_59()
    {
        DateTimeOffset auction = Msk(Monday, 18, 59);
        MinutePath path = Path(Msk(Monday, 18), Msk(Monday.AddDays(1), 14), open => 300m, low: open => open == auction ? 293m : null);
        double entry = 300 * (1 + Shares.Slippage);

        CycleOutcome outcome = CycleRun.Simulate(path, Msk(Monday, 18), new TradePlan(TradeSide.Long, TimeSpan.FromHours(4), stop: 1 - (294 / entry)), Shares, 100, calendar: Calendar);

        Assert.That(outcome.ExitReason, Is.EqualTo(CycleExit.Stop));
        Assert.That(outcome.Fills[^1].Moment, Is.EqualTo(auction));
        Assert.That(outcome.Fills[^1].Price, Is.EqualTo(294 * (1 - Shares.Slippage)).Within(1e-6));
    }

    [Test]
    public void A_horizon_through_a_day_without_a_schedule_is_left_out_on_coverage()
    {
        var calendar = new TradingCalendar(Weekdays(Monday, Monday.AddDays(5)));
        MinutePath path = Path(Msk(Monday.AddDays(4), 17), Msk(Monday.AddDays(7), 14), open => 300m, calendar: calendar);

        CycleOutcome outcome = CycleRun.Simulate(path, Msk(Monday.AddDays(4), 18), new TradePlan(TradeSide.Long, TimeSpan.FromHours(4)), Shares, 100, calendar: calendar);
        TradeExit exit = CycleRun.Exit(path, Msk(Monday.AddDays(4), 18), new TradePlan(TradeSide.Long, TimeSpan.FromHours(4)), Shares, calendar);

        Assert.That(outcome.Status, Is.EqualTo(TradeStatus.Coverage));
        Assert.That(exit.Status, Is.EqualTo(TradeStatus.Coverage));
    }

    [Test]
    public void The_exit_of_a_plan_is_where_its_simulation_closes()
    {
        MinutePath path = Path(Msk(Monday, 17), Msk(Monday.AddDays(1), 14), open => 300m);
        var plan = new TradePlan(TradeSide.Long, TimeSpan.FromHours(4));

        TradeExit exit = CycleRun.Exit(path, Msk(Monday, 18), plan, Shares, Calendar);

        Assert.That(exit.Time, Is.EqualTo(Msk(Monday.AddDays(1), 13, 5)));
    }

    [Test]
    public void An_order_on_the_candle_closed_at_19_00_is_refused_on_the_session()
    {
        MinutePath path = Path(Msk(Monday, 17), Msk(Monday.AddDays(1), 14), open => 300m);

        var cycle = Cycle.Open(path, Step(Msk(Monday, 19), EntrySide.Long), EntrySide.Long, Shares, venue: new TradeVenue(Calendar, ShortAllowed: true));

        Assert.That(cycle.Status, Is.EqualTo(TradeStatus.Session));
        Assert.That(cycle.Opened, Is.False);
        Assert.That(cycle.Result!.Status, Is.EqualTo(TradeStatus.Session));
    }

    [Test]
    public void An_order_on_the_candle_closed_at_18_00_enters_at_the_first_minute_with_trades_from_18_00()
    {
        MinutePath path = Path(Msk(Monday, 17), Msk(Monday.AddDays(1), 14), open => 300m, quietFrom: Msk(Monday, 18), quietUntil: Msk(Monday, 18, 3));

        var cycle = Cycle.Open(path, Step(Msk(Monday, 18), EntrySide.Long), EntrySide.Long, Shares, venue: new TradeVenue(Calendar));

        Assert.That(cycle.Status, Is.EqualTo(TradeStatus.Ok));
        Assert.That(cycle.Result!.Fills[0].Moment, Is.EqualTo(Msk(Monday, 18, 3)));
    }

    [Test]
    public void A_pair_of_Bybit_is_never_refused_on_the_session()
    {
        Assert.That(TradeVenue.Bybit.Refusal(Msk(Monday, 19), EntrySide.Short), Is.Null);
    }

    [Test]
    public void A_random_entry_never_falls_on_a_candle_of_the_end_of_trading()
    {
        var design = new BacktestDesign(Msk(Monday, 0), Msk(Monday.AddDays(7), 0), TimeSpan.FromHours(4), "seed", Shares) { Venue = new TradeVenue(Calendar) };
        var randoms = new RandomEntries("SBER", [], design, _ => TimeSpan.FromHours(4));

        IReadOnlyList<DateTimeOffset> candidates = randoms.Candidates(Blocks.Of(Msk(Monday, 12), design.Block));

        Assert.That(candidates, Is.Not.Empty);
        Assert.That(candidates.Select(close => TimeOnly.FromDateTime((close + TradingCalendar.Moscow).UtcDateTime)).Distinct().Order(), Is.EqualTo(new[] { new TimeOnly(14, 0), new TimeOnly(18, 0) }), "the closes of 4h, the one at 19:00 left out");
    }

    [Test]
    public void A_short_of_a_share_that_may_not_be_shorted_is_refused_and_a_long_is_not()
    {
        MinutePath path = Path(Msk(Monday, 11), Msk(Monday, 18), open => 300m);
        var venue = new TradeVenue(Calendar, ShortAllowed: false);

        var shortCycle = Cycle.Open(path, Step(Msk(Monday, 12), EntrySide.Short), EntrySide.Short, Shares, venue: venue);
        var longCycle = Cycle.Open(path, Step(Msk(Monday, 12), EntrySide.Long), EntrySide.Long, Shares, venue: venue);

        Assert.That(shortCycle.Status, Is.EqualTo(TradeStatus.Short));
        Assert.That(longCycle.Status, Is.EqualTo(TradeStatus.Ok));
    }

    [Test]
    public void A_short_from_Friday_17_00_to_Monday_11_00_pays_three_nights()
    {
        var friday = new DateOnly(2026, 12, 4);

        Assert.That(CycleRun.Nights(Msk(friday, 17), Msk(friday.AddDays(3), 11)), Is.EqualTo(3));
        CycleOutcome outcome = Short(Msk(friday, 17), Msk(friday.AddDays(3), 11));

        Assert.That(outcome.Carry, Is.EqualTo(0.0021).Within(1e-12));
        Assert.That(outcome.ToTrade().Carry, Is.EqualTo(0.0021).Within(1e-12));
    }

    [Test]
    public void A_short_inside_a_day_pays_no_night()
    {
        CycleOutcome outcome = Short(Msk(Monday, 11), Msk(Monday, 17));

        Assert.That(outcome.Carry, Is.Zero);
    }

    [Test]
    public void A_long_over_two_nights_pays_no_fee_of_a_night_and_no_funding()
    {
        MinutePath path = Path(Msk(Monday, 11), Msk(Monday.AddDays(2), 14), open => 300m);

        CycleOutcome outcome = CycleRun.Simulate(path, Msk(Monday, 12), new TradePlan(TradeSide.Long, TimeSpan.FromHours(18)), Shares, 100, calendar: Calendar);

        Assert.That(outcome.Status, Is.EqualTo(TradeStatus.Ok));
        Assert.That(CycleRun.Nights(outcome.Fills[0].Moment, outcome.Fills[^1].Moment), Is.EqualTo(2));
        Assert.That(outcome.Carry, Is.Null);
        Assert.That(outcome.Funding, Is.Zero);
    }

    [Test]
    public void The_costs_of_a_share_by_default_are_the_fee_and_the_slippage_of_0_05_and_the_night_of_0_07_percent()
    {
        Assert.That(Shares, Is.EqualTo(new TradeCosts(0.0005, 0.0005, Funding: false, MakerFee: 0.0005, ShortNightFee: 0.0007)));
        Assert.That(TradeCosts.For(Exchange.Bybit, ShareCosts.Default), Is.SameAs(TradeCosts.Default));
    }

    [Test]
    public void A_trade_of_a_pair_of_Bybit_keeps_its_outcome_and_has_no_fee_of_a_night()
    {
        var start = new DateTimeOffset(2026, 12, 4, 17, 0, 0, TimeSpan.Zero);
        MinutePath path = Path(start, start.AddDays(4), open => 300m, calendar: TradingCalendar.Always);
        var plan = new TradePlan(TradeSide.Short, TimeSpan.FromHours(66));

        CycleOutcome always = CycleRun.Simulate(path, start, plan, TradeCosts.Default with { Funding = false }, 100, calendar: TradingCalendar.Always);
        CycleOutcome none = CycleRun.Simulate(path, start, plan, TradeCosts.Default with { Funding = false }, 100);

        Assert.That(always, Is.EqualTo(none).Using<CycleOutcome>((a, b) => a.Net == b.Net && a.Fills.SequenceEqual(b.Fills) && a.Carry == b.Carry));
        Assert.That(always.Carry, Is.Null);
        Assert.That(always.Fills[^1].Moment, Is.EqualTo(start.AddHours(66)), "wall time");
    }

    // A short of a share with a flat price from the entry to the exit by its time.
    private static CycleOutcome Short(DateTimeOffset entry, DateTimeOffset exit)
    {
        MinutePath path = Path(entry, exit.AddHours(1), open => 300m);
        TimeSpan trading = Calendar.Elapsed(entry, exit);
        return CycleRun.Simulate(path, entry, new TradePlan(TradeSide.Short, trading), Shares, 100, calendar: Calendar);
    }

    private static StrategyStep Step(DateTimeOffset moment, EntrySide side)
    {
        return new StrategyStep(moment, side, TimeSpan.FromHours(4), ExitDistance.None, ExitDistance.None);
    }

    // The minute path of a share from its minutes of every session, the evening ones too: the open is the price of the
    // minute, the high 0.5 above, the low 0.5 below or the one given, the close 0.1 above plus a thousandth for each minute of
    // the hour; minutes in [quietFrom, quietUntil) and those quiet tells have no trades.
    private static MinutePath Path(
        DateTimeOffset from,
        DateTimeOffset to,
        Func<DateTimeOffset, decimal> price,
        DateTimeOffset? quietFrom = null,
        DateTimeOffset? quietUntil = null,
        Func<DateTimeOffset, decimal?>? low = null,
        TradingCalendar? calendar = null,
        Func<DateTimeOffset, bool>? quiet = null)
    {
        List<HistoryCandle> minutes = [];
        for (DateTimeOffset open = from; open < to; open += TimeSpan.FromMinutes(1))
        {
            if ((open >= quietFrom && open < (quietUntil ?? DateTimeOffset.MaxValue)) || quiet?.Invoke(open) == true)
            {
                continue;
            }

            decimal value = price(open);
            decimal close = value + 0.1m + (open.Minute * 0.001m);
            minutes.Add(new HistoryCandle(open, Text(value), Text(value + 0.5m), Text(low?.Invoke(open) ?? value - 0.5m), Text(close), "10", null, null));
        }

        return MinutePaths.Build(from, to, new HistoryRead<HistoryCandle>([new TimeRange(from, to)], minutes), new HistoryRead<HistoryPayment>([], []), calendar ?? Calendar);
    }

    private static string Text(decimal value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }
}
