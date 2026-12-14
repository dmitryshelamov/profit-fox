using ProfitFox.Domain.Entities.Candidates;
using ProfitFox.Domain.Services.Candidates;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Execution;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Tests.Unit.Domain.Services.Candidates;

/// <summary>
///     Change add-idea-candidate-shadow, tasks 2.2–2.3, 3.1–3.2: the rules of the shadow selection — the book, the checks of
///     the admission and of the entry, the walk of the minutes, the funding and the result.
/// </summary>
public sealed class CandidateRulesTests
{
    private static readonly DateTimeOffset Noon = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static readonly CandidateProfile Profile = new CandidateProfile
    {
        Version = "v1",
        Symbols = ["BTCUSDT"],
        Combos = [new CandidateCombo(Guid.NewGuid(), 1, "4h", EntrySide.Long)],
        TakerFee = 0.0005m,
        ExtraCostBps = 5m,
        MaxSpreadBps = 10m,
        MaxAdverseBps = 30m,
        MaxSlippageBps = 10m,
        MinRewardRisk = 1m
    };

    private static OrderBookSnapshot Book(decimal bid, decimal ask, decimal size = 10, DateTimeOffset? at = null)
    {
        DateTimeOffset exchange = at ?? Noon;
        return new OrderBookSnapshot(
            "BTCUSDT",
            [new BookLevel(bid, size), new BookLevel(bid - 1, size)],
            [new BookLevel(ask, size), new BookLevel(ask + 1, size)],
            exchange,
            exchange + TimeSpan.FromMilliseconds(100));
    }

    /// <summary>
    ///     Change use-live-book-in-candidate-pilot, task 3.2 (spec «Книга тихой пары остаётся годной»): the live book has no
    ///     limit of age — a book that last changed minutes ago passes as one that changed now.
    /// </summary>
    [Test]
    public void A_book_that_has_not_changed_for_minutes_passes_as_a_new_one()
    {
        OrderBookSnapshot quiet = Book(100, 100.05m, at: Noon.AddMinutes(-7)) with { ReceivedAt = Noon };

        Assert.That(CandidateRules.BookProblem(quiet), Is.Null);
        Assert.That(CandidateRules.Check(Profile, quiet, EntrySide.Long, 1, 100, 98, 103).Passed, Is.True);
    }

    [Test]
    public void The_book_keeps_at_most_the_asked_levels_a_side()
    {
        var deep = new OrderBookSnapshot("BTCUSDT", [.. Enumerable.Range(0, 50).Select(index => new BookLevel(100 - index, 1))], [.. Enumerable.Range(0, 50).Select(index => new BookLevel(101 + index, 1))], Noon, Noon);

        OrderBookSnapshot top = deep.Top(25);

        Assert.That((top.Bids.Count, top.Asks.Count, top.Bids[24].Price, top.Asks[24].Price), Is.EqualTo((25, 25, 76m, 125m)));
        Assert.That(Book(100, 101).Top(25), Is.EqualTo(Book(100, 101)));
    }

    [Test]
    public void A_long_buys_the_asks_and_a_short_sells_the_bids_over_several_levels()
    {
        var book = new OrderBookSnapshot("BTCUSDT", [new BookLevel(99, 1), new BookLevel(98, 3)], [new BookLevel(101, 1), new BookLevel(102, 3)], Noon, Noon);

        BookFill buy = CandidateRules.Fill(CandidateRules.Taken(book, EntrySide.Long), 2);
        BookFill sell = CandidateRules.Fill(CandidateRules.Taken(book, EntrySide.Short), 2);
        BookFill exit = CandidateRules.Fill(CandidateRules.Taken(book, EntrySide.Long, exit: true), 2);

        Assert.That((buy.Average, buy.Best, buy.Covered), Is.EqualTo((101.5m, 101m, true)));
        Assert.That((sell.Average, sell.Best, sell.Covered), Is.EqualTo((98.5m, 99m, true)));
        Assert.That(exit.Average, Is.EqualTo(98.5m), "a long exits by selling the bids");
    }

    [Test]
    public void Too_little_visible_depth_does_not_cover_the_quantity()
    {
        var book = new OrderBookSnapshot("BTCUSDT", [new BookLevel(100.95m, 1)], [new BookLevel(101, 1), new BookLevel(101.01m, 1)], Noon, Noon);

        Assert.That(CandidateRules.Fill(book.Asks, 2.5m).Covered, Is.False);
        Assert.That(CandidateRules.Check(Profile, book, EntrySide.Long, 2.5m, 101, 90, 120).Reason, Is.EqualTo(CandidateReasons.Depth));
    }

    [Test]
    public void The_quantity_is_rounded_down_to_the_step_and_refused_under_the_least()
    {
        var rules = new PairRules("BTCUSDT", QuantityStep: 0.001m, MinQuantity: 0.001m, MinNotional: 5m, TickSize: 0.1m, MaxLeverage: 100, Trading: true);

        Assert.That(CandidateRules.Quantity(rules, 100, 96_000), Is.EqualTo(0.001m));
        Assert.That(CandidateRules.Quantity(rules, 50, 96_000), Is.Null, "0.0005 rounds to zero");
        Assert.That(CandidateRules.Quantity(rules with { MinNotional = 200 }, 100, 96_000), Is.Null);
    }

    [Test]
    public void A_missing_empty_or_crossed_book_may_pass_later_and_a_wide_spread_too()
    {
        Assert.That(CandidateRules.Check(Profile, null, EntrySide.Long, 1, 100, 90, 120), Is.EqualTo(new CandidateCheck(CandidateReasons.BookUnavailable, true, null)));
        Assert.That(CandidateRules.Check(Profile, Book(100.1m, 100.05m), EntrySide.Long, 1, 100, 90, 120).Reason, Is.EqualTo(CandidateReasons.BookCrossed));
        var empty = new OrderBookSnapshot("BTCUSDT", [], [new BookLevel(100, 1)], Noon, Noon);
        Assert.That(CandidateRules.Check(Profile, empty, EntrySide.Long, 1, 100, 90, 120).Reason, Is.EqualTo(CandidateReasons.BookEmpty));
        CandidateCheck wide = CandidateRules.Check(Profile, Book(100, 100.2m), EntrySide.Long, 1, 100, 90, 120);
        Assert.That((wide.Reason, wide.Transient), Is.EqualTo((CandidateReasons.Spread, true)), "20 bps above the limit of 10");
    }

    [Test]
    public void A_price_past_a_level_or_moved_against_the_side_ends_the_attempt()
    {
        Assert.That(CandidateRules.Check(Profile, Book(89.99m, 90m), EntrySide.Long, 1, 100, 90, 120).Reason, Is.EqualTo(CandidateReasons.PastStop));
        Assert.That(CandidateRules.Check(Profile, Book(120m, 120.05m), EntrySide.Long, 1, 100, 90, 120).Reason, Is.EqualTo(CandidateReasons.PastTarget));
        CandidateCheck adverse = CandidateRules.Check(Profile, Book(100.39m, 100.4m), EntrySide.Long, 1, 100, 90, 120);
        Assert.That((adverse.Reason, adverse.Transient), Is.EqualTo((CandidateReasons.Adverse, false)), "40 bps above the reference of a long");
        Assert.That(CandidateRules.Check(Profile, Book(99.6m, 99.61m), EntrySide.Short, 1, 100, 110, 80).Reason, Is.EqualTo(CandidateReasons.Adverse), "40 bps below the reference of a short");
    }

    [Test]
    public void The_result_at_the_target_after_costs_has_to_cover_the_risk()
    {
        // Entry 100.05, stop 99, target 101: reward 0.95 − fees 0.10 − reserve 0.05 = 0.80 against a risk of 1.05.
        CandidateCheck short_ = CandidateRules.Check(Profile, Book(100, 100.05m), EntrySide.Long, 1, 100, 99, 101);
        Assert.That(short_.Reason, Is.EqualTo(CandidateReasons.RewardRisk));
        Assert.That(CandidateRules.RewardRisk(Profile, 1, 100.05m, 99, 101), Is.EqualTo((0.95m - 0.0005m * 201.05m - 0.0005m * 100.05m) / 1.05m));
        CandidateCheck passed = CandidateRules.Check(Profile, Book(100, 100.05m), EntrySide.Long, 1, 100, 98, 103);
        Assert.That((passed.Passed, passed.Fill!.Average), Is.EqualTo((true, 100.05m)));
    }

    [Test]
    public void Slippage_over_the_depth_above_the_limit_ends_the_attempt()
    {
        var book = new OrderBookSnapshot("BTCUSDT", [new BookLevel(99.95m, 5)], [new BookLevel(100, 0.1m), new BookLevel(100.5m, 5)], Noon, Noon);

        Assert.That(CandidateRules.Check(Profile, book, EntrySide.Long, 1, 100, 95, 110).Reason, Is.EqualTo(CandidateReasons.Slippage));
    }

    /// <summary>
    ///     Change use-live-book-in-candidate-pilot, task 4.2: a trade at a level or past it triggers, for a long and a short.
    /// </summary>
    [Test]
    public void A_trade_at_a_level_or_past_it_triggers_and_one_between_does_not()
    {
        Assert.That(new[] { 95m, 94.5m, 105m, 106m, 100m }.Select(price => CandidateRules.Trigger(EntrySide.Long, 95, 105, price)),
            Is.EqualTo(new[] { ExitReason.Stop, ExitReason.Stop, ExitReason.Target, ExitReason.Target, ExitReason.None }));
        Assert.That(new[] { 105m, 106m, 95m, 94m, 100m }.Select(price => CandidateRules.Trigger(EntrySide.Short, 105, 95, price)),
            Is.EqualTo(new[] { ExitReason.Stop, ExitReason.Stop, ExitReason.Target, ExitReason.Target, ExitReason.None }));
    }

    [Test]
    public void A_minute_that_touched_both_levels_exits_by_the_stop_and_is_ambiguous()
    {
        ClosedCandle[] minutes = [Minute(Noon, 100, 101, 99.5m), Minute(Noon.AddMinutes(1), 100, 106, 94)];

        MinuteScan scan = CandidateRules.Scan(EntrySide.Long, 95, 105, Noon.AddHours(4), Noon, minutes);

        Assert.That(scan, Is.EqualTo(new MinuteScan(Noon.AddMinutes(2), ExitReason.Stop, true, Noon.AddMinutes(2), false)));
    }

    [Test]
    public void The_end_with_no_earlier_trigger_exits_by_time_once_every_minute_came()
    {
        DateTimeOffset until = Noon.AddMinutes(3);
        ClosedCandle[] minutes = [Minute(Noon, 100, 101, 99), Minute(Noon.AddMinutes(1), 100, 101, 99), Minute(Noon.AddMinutes(2), 100, 101, 99)];

        Assert.That(CandidateRules.Scan(EntrySide.Long, 95, 105, until, Noon, minutes.Take(2)), Is.EqualTo(new MinuteScan(Noon.AddMinutes(2), ExitReason.None, false, null, false)), "the last minute has not come yet");
        Assert.That(CandidateRules.Scan(EntrySide.Long, 95, 105, until, Noon, minutes), Is.EqualTo(new MinuteScan(until, ExitReason.Time, false, until, false)));
    }

    [Test]
    public void A_missing_minute_before_a_later_one_is_a_hole()
    {
        ClosedCandle[] minutes = [Minute(Noon, 100, 101, 99), Minute(Noon.AddMinutes(2), 100, 101, 99)];

        Assert.That(CandidateRules.Scan(EntrySide.Short, 105, 95, Noon.AddHours(1), Noon, minutes).Gap, Is.True);
    }

    /// <summary>
    ///     Review finding 4: a minute the service covers but gives no candle for had no trades — no hole; the quiet end of the
    ///     position it covers exits by time.
    /// </summary>
    [Test]
    public void A_covered_minute_without_a_candle_had_no_trades()
    {
        ClosedCandle[] minutes = [Minute(Noon, 100, 101, 99), Minute(Noon.AddMinutes(2), 100, 101, 99)];
        TimeRange[] covered = [new TimeRange(Noon.AddHours(-1), Noon.AddMinutes(4))];

        Assert.That(CandidateRules.Scan(EntrySide.Long, 95, 105, Noon.AddMinutes(4), Noon, minutes, covered), Is.EqualTo(new MinuteScan(Noon.AddMinutes(4), ExitReason.Time, false, Noon.AddMinutes(4), false)));
        Assert.That(CandidateRules.Scan(EntrySide.Long, 95, 105, Noon.AddMinutes(4), Noon, minutes, [new TimeRange(Noon, Noon.AddMinutes(1))]).Gap, Is.True, "12:01 is not covered");
        Assert.That(CandidateRules.Scan(EntrySide.Long, 95, 105, Noon.AddMinutes(10), Noon, minutes, covered).CheckedUntil, Is.EqualTo(Noon.AddMinutes(4)), "not past the cover");
    }

    /// <summary>
    ///     Review finding 5: a pair that settles every four hours needs its payment at 20:00 too.
    /// </summary>
    [Test]
    public void Funding_follows_the_interval_of_the_pair()
    {
        var entry = new DateTimeOffset(2026, 12, 2, 17, 0, 0, TimeSpan.Zero);
        var exit = new DateTimeOffset(2026, 12, 2, 23, 0, 0, TimeSpan.Zero);

        Assert.That(CandidateRules.FundingComplete(entry, exit, [], TimeSpan.FromHours(8)), Is.True, "no 8h settlement inside");
        Assert.That(CandidateRules.FundingComplete(entry, exit, [], TimeSpan.FromHours(4)), Is.False, "20:00 of a 4h pair");
        Assert.That(CandidateRules.FundingComplete(entry, exit, [new FundingPayment(entry.AddHours(3), 0.0001m)], TimeSpan.FromHours(4)), Is.True);
    }

    [Test]
    public void The_minute_of_the_entry_gives_no_trigger()
    {
        var attempt = new CandidateAttempt
        {
            Id = Guid.NewGuid(), GroupId = Guid.NewGuid(), IdeaId = Guid.NewGuid(), ProfileVersion = "v1", Symbol = "BTCUSDT", Side = EntrySide.Long,
            UtcDay = new DateOnly(2026, 12, 2), Quantity = 1, ReferencePrice = 100, StopPrice = 95, TargetPrice = 105, Until = Noon.AddHours(4),
            DecidedAt = Noon, DueAt = Noon, Deadline = Noon.AddMinutes(1), EntryReceivedAt = Noon.AddSeconds(3)
        };
        ClosedCandle[] minutes = [Minute(Noon, 100, 110, 90), Minute(Noon.AddMinutes(1), 100, 101, 99)];

        Assert.That(attempt.FirstMinute, Is.EqualTo(Noon.AddMinutes(1)));
        Assert.That(CandidateRules.Scan(EntrySide.Long, 95, 105, attempt.Until, attempt.FirstMinute, minutes).Reason, Is.EqualTo(ExitReason.None));
    }

    [Test]
    public void Funding_is_complete_when_every_eight_hour_settlement_inside_has_a_payment()
    {
        var entry = new DateTimeOffset(2026, 12, 2, 7, 30, 0, TimeSpan.Zero);
        var exit = new DateTimeOffset(2026, 12, 2, 16, 0, 0, TimeSpan.Zero);
        var eight = new FundingPayment(new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero), 0.0001m);
        var sixteen = new FundingPayment(exit, 0.0001m);

        Assert.That(CandidateRules.FundingComplete(entry, exit, [eight, sixteen]), Is.True);
        Assert.That(CandidateRules.FundingComplete(entry, exit, [eight]), Is.False, "16:00 is the moment of the exit and counts");
        Assert.That(CandidateRules.FundingComplete(entry, entry.AddHours(0.4), []), Is.True, "no settlement inside");
    }

    [Test]
    public void The_result_is_the_directed_difference_less_both_fees_with_signed_funding()
    {
        DateTimeOffset exitAt = Noon.AddHours(8);
        FundingPayment[] payments = [new FundingPayment(Noon.AddHours(4), 0.0001m), new FundingPayment(Noon.AddHours(-1), 0.5m)];

        CandidateOutcome long_ = CandidateRules.Outcome(Profile, EntrySide.Long, 2, 100, 103, 98, Noon, exitAt, payments);
        CandidateOutcome short_ = CandidateRules.Outcome(Profile, EntrySide.Short, 2, 100, 103, 102, Noon, exitAt, payments);

        // Long: gross 6, fees 0.0005 × (200 + 206) = 0.203, funding −0.0001 × 200 = −0.02; R over 2 × 2.
        Assert.That(long_, Is.EqualTo(new CandidateOutcome(6, 0.203m, -0.02m, 5.777m, 5.777m / 200 * 10_000, 5.777m / 4)));
        Assert.That((short_.Gross, short_.Funding, short_.Net), Is.EqualTo((-6m, 0.02m, -6.183m)), "a short receives a positive rate");
    }

    /// <summary>
    ///     Change use-live-book-in-candidate-pilot, task 1.2 (spec «Несколько идей одной стороны»): the highest priority, then
    ///     the higher score, then the earliest, then the least id.
    /// </summary>
    [Test]
    public void The_representative_is_the_highest_priority_then_the_higher_score_then_the_earliest_then_the_least_id()
    {
        CandidateEvent first = Event(priority: 1, Noon, score: 9);
        CandidateEvent best = Event(priority: 0, Noon.AddSeconds(1));
        CandidateEvent tie = Event(priority: 0, Noon.AddSeconds(1));
        CandidateEvent scored = Event(priority: 0, Noon.AddSeconds(2), score: 1.5m);

        Assert.That(CandidateRules.Representative([first, best, tie]), Is.SameAs(best.IdeaId.CompareTo(tie.IdeaId) < 0 ? best : tie));
        Assert.That(CandidateRules.Representative([first, Event(priority: 1, Noon.AddSeconds(1), score: 9)]), Is.SameAs(first));
        Assert.That(CandidateRules.Representative([first, best, tie, scored]), Is.SameAs(scored), "a later idea of a higher score");
        Assert.That(CandidateRules.Representative([first, Event(priority: 1, Noon.AddSeconds(5), score: 10)]).Score, Is.EqualTo(10m));
    }

    private static CandidateEvent Event(int priority, DateTimeOffset available, decimal score = 0)
    {
        return new CandidateEvent
        {
            IdeaId = Guid.NewGuid(), ProfileVersion = "v1", Symbol = "BTCUSDT", Side = EntrySide.Long, StrategyId = Guid.NewGuid(), StrategyVersion = 1,
            Timeframe = "4h", Moment = Noon, AvailableAt = available, Score = score, Priority = priority
        };
    }

    private static ClosedCandle Minute(DateTimeOffset open, decimal close, decimal high, decimal low)
    {
        return new ClosedCandle(open, open.AddMinutes(1), close, high, low, close, 1);
    }
}
