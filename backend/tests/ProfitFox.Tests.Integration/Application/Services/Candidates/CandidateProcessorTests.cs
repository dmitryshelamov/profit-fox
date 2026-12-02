using ProfitFox.Application.Services.Candidates;
using ProfitFox.Domain.Entities.Candidates;
using ProfitFox.Domain.Entities.Candidates.Enums;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

using static ProfitFox.Tests.Integration.Application.Services.Candidates.CandidateBench;

namespace ProfitFox.Tests.Integration.Application.Services.Candidates;

/// <summary>
///     Change add-idea-candidate-shadow, tasks 2.1–2.4, 3.1–3.3: the pilot from the birth of an idea to its virtual result on
///     the test database and a fake public market — the group and its decision, the virtual entry after the delay, the walk of
///     the minutes, the exit by the book and the result with fees and funding — with a second Worker and a restart in the
///     middle, the limit of the day, the data that is missing, a downtime and a pilot switched off. No order, no key.
/// </summary>
[NonParallelizable]
public sealed class CandidateProcessorTests
{
    [SetUp]
    public async Task Empty()
    {
        await BenchDatabase.Reset();
    }

    /// <summary>
    ///     Spec idea-candidate-shadow «Корректный виртуальный вход», «Повтор после смены Worker»: two Workers decide the group
    ///     at once and enter at once, a third one after a restart follows the position: one decision, one place of the day, one
    ///     attempt, one entry and one result, and the exchange heard only public reads.
    /// </summary>
    [Test]
    public async Task An_idea_goes_from_its_birth_to_a_virtual_result_once_across_Workers_and_a_restart()
    {
        var bench = new CandidateBench();
        Idea idea = await bench.Born(Noon.AddSeconds(5));
        CandidateProcessor first = bench.Worker();
        CandidateProcessor second = bench.Worker();
        bench.Books.Set("BTCUSDT", 100.00m, 100.02m);

        await bench.At(Noon.AddSeconds(6), first, second);
        Assert.That((await bench.Event(idea.Id)).Decision, Is.EqualTo(CandidateDecision.Pending), "the window of the group ends at 12:00:07");

        await bench.At(Noon.AddSeconds(8), first, second);
        CandidateEvent decided = await bench.Event(idea.Id);
        CandidateAttempt waiting = await bench.Attempt(idea.Id);
        Assert.That((decided.Decision, decided.ReasonCode, decided.RepresentativeId), Is.EqualTo((CandidateDecision.Admitted, "admitted", (Guid?)idea.Id)));
        Assert.That((waiting.State, waiting.Quantity, waiting.StopPrice, waiting.TargetPrice, waiting.ReferencePrice, waiting.DueAt), Is.EqualTo((CandidateAttemptState.Waiting, 0.99m, 98m, 103m, 100m, Noon.AddSeconds(10))));
        Assert.That((await Count("candidate_groups"), await Count("candidate_attempts"), await bench.Candidates.UsedAsync(DateOnly.FromDateTime(Noon.UtcDateTime), CancellationToken.None)), Is.EqualTo((1, 1, 1)));

        bench.Books.Set("BTCUSDT", 100.01m, 100.03m);
        await bench.At(Noon.AddSeconds(11), first, second);
        CandidateAttempt open = await bench.Attempt(idea.Id);
        Assert.That((open.State, open.EntryPrice, open.EntryBest, open.EntryReceivedAt, open.FirstMinute), Is.EqualTo((CandidateAttemptState.Open, (decimal?)100.03m, (decimal?)100.03m, (DateTimeOffset?)Noon.AddSeconds(11), Noon.AddMinutes(1))));

        // A restart: a new Worker follows the position from what the journal holds.
        CandidateProcessor restarted = bench.Worker();
        bench.Minutes("BTCUSDT", Noon, 15, open => open == Noon.AddMinutes(10) ? (103.2m, 100.4m) : null);
        bench.Books.Set("BTCUSDT", 103.10m, 103.12m);
        await bench.At(Noon.AddMinutes(11).AddSeconds(30), restarted);

        CandidateAttempt closed = await bench.Attempt(idea.Id);
        Assert.That((closed.State, closed.ExitReason, closed.Ambiguous, closed.TriggerAt, closed.ExitPrice), Is.EqualTo((CandidateAttemptState.Closed, ExitReason.Target, false, (DateTimeOffset?)Noon.AddMinutes(11), (decimal?)103.10m)));
        decimal gross = (103.10m - 100.03m) * 0.99m;
        decimal fees = 0.0005m * (0.99m * 100.03m + 0.99m * 103.10m);
        Assert.That((closed.Gross, closed.Fees, closed.Funding, closed.Net), Is.EqualTo(((decimal?)gross, (decimal?)fees, (decimal?)0m, (decimal?)(gross - fees))));
        Assert.That(closed.NetR, Is.EqualTo((gross - fees) / (0.99m * 2.03m)));
        Assert.That(closed.NetBps, Is.EqualTo((gross - fees) / (0.99m * 100.03m) * 10_000m));

        Assert.That(bench.Bybit.Calls.Select(call => (call.Call, call.ApiKey)).Distinct(), Is.EqualTo(new[] { ("instruments-info", "") }), "only the public rules of the pair");
        Assert.That((await Count("trades"), await Count("trade_orders"), await Count("exchange_accounts")), Is.EqualTo((0, 0, 0)));
        Assert.That(await Count("candidate_attempts"), Is.EqualTo(1));
    }

    /// <summary>
    ///     Spec «Несколько идей одной стороны», «Два направления в одном окне»: the highest priority represents the group even
    ///     when it came later, the other is its duplicate; a long and a short in one window are a conflict with no attempt.
    /// </summary>
    [Test]
    public async Task Duplicates_follow_the_priority_and_two_sides_are_a_conflict()
    {
        var bench = new CandidateBench();
        Idea lower = await bench.Born(Noon.AddSeconds(5), strategy: Other, version: 1);
        Idea ethLong = await bench.Born(Noon.AddSeconds(5), symbol: "ETHUSDT");
        Idea higher = await bench.Born(Noon.AddSeconds(6));
        Idea ethShort = await bench.Born(Noon.AddSeconds(6), symbol: "ETHUSDT", strategy: Other, version: 1, side: EntrySide.Short);
        bench.Books.Set("BTCUSDT", 100.00m, 100.02m);
        bench.Books.Set("ETHUSDT", 100.00m, 100.02m);

        await bench.At(Noon.AddSeconds(8), bench.Worker());

        CandidateEvent duplicate = await bench.Event(lower.Id);
        Assert.That(((await bench.Event(higher.Id)).Decision, duplicate.Decision, duplicate.ReasonCode, duplicate.RepresentativeId, duplicate.AttemptId),
            Is.EqualTo((CandidateDecision.Admitted, CandidateDecision.Duplicate, "duplicate", (Guid?)higher.Id, (await bench.Event(higher.Id)).AttemptId)));
        Assert.That(((await bench.Event(ethLong.Id)).ReasonCode, (await bench.Event(ethShort.Id)).ReasonCode, (await bench.Event(ethShort.Id)).AttemptId), Is.EqualTo(("conflict", "conflict", (Guid?)null)));
        Assert.That(bench.Books.Requests.Select(request => request.Symbol), Is.EqualTo(new[] { "BTCUSDT" }), "a conflict asks no book");
    }

    /// <summary>
    ///     Spec «Поздний сигнал и занятая пара»: an idea that comes after the decision of its group is late and changes nothing;
    ///     one of a later candle of the pair is refused while the pair holds the attempt.
    /// </summary>
    [Test]
    public async Task A_late_idea_and_a_busy_pair_change_no_decision()
    {
        var bench = new CandidateBench();
        Idea first = await bench.Born(Noon.AddSeconds(5));
        bench.Books.Set("BTCUSDT", 100.00m, 100.02m);
        CandidateProcessor worker = bench.Worker();
        await bench.At(Noon.AddSeconds(8), worker);

        Idea late = await bench.Born(Noon.AddSeconds(9), strategy: Other, version: 1);
        bench.Books.Set("BTCUSDT", 100.01m, 100.03m);
        await bench.At(Noon.AddSeconds(11), worker);
        Idea next = await bench.Born(Noon.AddMinutes(5).AddSeconds(5), moment: Noon.AddMinutes(5));
        await bench.At(Noon.AddMinutes(5).AddSeconds(8), worker);

        CandidateEvent lateEvent = await bench.Event(late.Id);
        CandidateEvent busy = await bench.Event(next.Id);
        Assert.That((lateEvent.Decision, lateEvent.ReasonCode, lateEvent.RepresentativeId, lateEvent.AttemptId), Is.EqualTo((CandidateDecision.Late, "late", (Guid?)first.Id, (await bench.Event(first.Id)).AttemptId)));
        Assert.That((busy.Decision, busy.ReasonCode), Is.EqualTo((CandidateDecision.Skipped, "pair-busy")));
        Assert.That((await bench.Event(first.Id)).Decision, Is.EqualTo(CandidateDecision.Admitted));
        Assert.That(await Count("candidate_attempts"), Is.EqualTo(1));
    }

    /// <summary>
    ///     Spec «Достигнут суточный лимит»: two admissions of one pass for the last place of the day get one place; the attempt
    ///     that then expires keeps it until the next UTC day.
    /// </summary>
    [Test]
    public async Task The_last_place_of_the_day_goes_to_one_attempt_and_is_not_given_back()
    {
        var bench = new CandidateBench(settings => settings.MaxAttemptsPerUtcDay = 1);
        Idea btc = await bench.Born(Noon.AddSeconds(5));
        Idea eth = await bench.Born(Noon.AddSeconds(5), symbol: "ETHUSDT");
        bench.Books.Set("BTCUSDT", 100.00m, 100.02m);
        bench.Books.Set("ETHUSDT", 100.00m, 100.02m);
        CandidateProcessor worker = bench.Worker();

        await bench.At(Noon.AddSeconds(8), worker, bench.Worker());

        string?[] reasons = [(await bench.Event(btc.Id)).ReasonCode, (await bench.Event(eth.Id)).ReasonCode];
        Assert.That(reasons, Is.EquivalentTo(new[] { "admitted", "daily-limit" }));
        Assert.That((await Count("candidate_attempts"), await bench.Candidates.UsedAsync(new DateOnly(2026, 12, 2), CancellationToken.None)), Is.EqualTo((1, 1)));

        // No book after the delay: the attempt expires and keeps its place.
        bench.Books.Clear("BTCUSDT");
        bench.Books.Clear("ETHUSDT");
        await bench.At(Noon.AddSeconds(11), worker);
        await bench.At(Noon.AddSeconds(45), worker);
        CandidateAttempt expired = await bench.Attempt(reasons[0] == "admitted" ? btc.Id : eth.Id);
        Assert.That((expired.State, expired.ReasonCode, expired.Net), Is.EqualTo((CandidateAttemptState.Expired, "expired", (decimal?)null)));

        Idea again = await bench.Born(Noon.AddMinutes(15).AddSeconds(5), moment: Noon.AddMinutes(15));
        bench.Books.Set("BTCUSDT", 100.00m, 100.02m);
        await bench.At(Noon.AddMinutes(15).AddSeconds(8), worker);
        Assert.That((await bench.Event(again.Id)).ReasonCode, Is.EqualTo("daily-limit"));

        DateTimeOffset tomorrow = Noon.AddHours(12);
        Idea nextDay = await bench.Born(tomorrow.AddSeconds(5), moment: tomorrow);
        await bench.At(tomorrow.AddSeconds(8), worker);
        Assert.That((await bench.Event(nextDay.Id)).ReasonCode, Is.EqualTo("admitted"));
        Assert.That(await bench.Candidates.UsedAsync(new DateOnly(2026, 12, 3), CancellationToken.None), Is.EqualTo(1));
    }

    /// <summary>
    ///     Spec «Цена ухудшилась до исполнения»: a price moved against the side past the limit, or too little depth for the
    ///     quantity, ends the attempt unfilled with its reason and no position.
    /// </summary>
    [Test]
    public async Task A_price_that_moved_or_a_thin_book_leaves_the_attempt_unfilled()
    {
        var bench = new CandidateBench();
        Idea moved = await bench.Born(Noon.AddSeconds(5));
        Idea thin = await bench.Born(Noon.AddSeconds(5), symbol: "ETHUSDT");
        bench.Books.Set("BTCUSDT", 100.00m, 100.02m);
        bench.Books.Set("ETHUSDT", 100.00m, 100.02m);
        CandidateProcessor worker = bench.Worker();
        await bench.At(Noon.AddSeconds(8), worker);

        bench.Books.Set("BTCUSDT", 100.49m, 100.50m);
        bench.Books.Set("ETHUSDT", 100.00m, 100.02m, size: 0.4m);
        await bench.At(Noon.AddSeconds(11), worker);

        CandidateAttempt adverse = await bench.Attempt(moved.Id);
        CandidateAttempt depth = await bench.Attempt(thin.Id);
        Assert.That((adverse.State, adverse.ReasonCode, adverse.EntryPrice), Is.EqualTo((CandidateAttemptState.Unfilled, "adverse", (decimal?)null)));
        Assert.That((depth.State, depth.ReasonCode, depth.EntryPrice), Is.EqualTo((CandidateAttemptState.Unfilled, "depth", (decimal?)null)));
    }

    /// <summary>
    ///     Spec «Пропуск значимых данных»: a minute missing before the trigger ends the position short of data with no result.
    /// </summary>
    [Test]
    public async Task A_hole_in_the_minutes_leaves_the_position_short_of_data_with_no_result()
    {
        var bench = new CandidateBench();
        Idea idea = await Open(bench);
        bench.Minutes("BTCUSDT", Noon, 8, null, Noon.AddMinutes(3));

        await bench.At(Noon.AddMinutes(7).AddSeconds(10), bench.Worker());

        CandidateAttempt attempt = await bench.Attempt(idea.Id);
        Assert.That((attempt.State, attempt.ReasonCode, attempt.Net, attempt.NetR, attempt.FinishedAt), Is.EqualTo((CandidateAttemptState.Insufficient, "minutes-gap", (decimal?)null, (decimal?)null, (DateTimeOffset?)Noon.AddMinutes(7).AddSeconds(10))));
    }

    /// <summary>
    ///     Spec «Выход по сроку», «Пропуск значимых данных»: at the end the exit is priced by the book and the reason settled by
    ///     the minutes; a settlement of funding inside the position with its payment gives the result with the funding, one
    ///     without it is short of data once the wait is over.
    /// </summary>
    [Test]
    public async Task The_end_exits_by_time_with_the_funding_paid_or_short_of_it()
    {
        var bench = new CandidateBench();
        Idea[] opened = await Open(bench, "BTCUSDT", "ETHUSDT");
        Idea paid = opened[0];
        Idea unpaid = opened[1];
        DateTimeOffset end = Noon.AddHours(4);
        bench.Minutes("BTCUSDT", Noon, 240);
        bench.Minutes("ETHUSDT", Noon, 240);
        bench.Market.Pay("BTCUSDT", end, 0.0001m);
        bench.Books.Set("BTCUSDT", 100.40m, 100.42m);
        bench.Books.Set("ETHUSDT", 100.40m, 100.42m);
        CandidateProcessor worker = bench.Worker();

        await bench.At(end.AddSeconds(5), worker);

        CandidateAttempt closed = await bench.Attempt(paid.Id);
        Assert.That((closed.State, closed.ExitReason, closed.TriggerAt, closed.ExitPrice), Is.EqualTo((CandidateAttemptState.Closed, ExitReason.Time, (DateTimeOffset?)end, (decimal?)100.40m)));
        Assert.That(closed.Funding, Is.EqualTo(-0.0001m * 0.99m * 100.03m), "a long pays a positive rate on the entry notional");
        CandidateAttempt waiting = await bench.Attempt(unpaid.Id);
        Assert.That((waiting.State, waiting.ExitReason, waiting.ExitPrice), Is.EqualTo((CandidateAttemptState.Open, ExitReason.Time, (decimal?)100.40m)), "the payment may still come");

        await bench.At(end.AddMinutes(10).AddSeconds(10), worker);

        CandidateAttempt insufficient = await bench.Attempt(unpaid.Id);
        Assert.That((insufficient.State, insufficient.ReasonCode, insufficient.Net, insufficient.Funding), Is.EqualTo((CandidateAttemptState.Insufficient, "funding-gap", (decimal?)null, (decimal?)null)));
    }

    /// <summary>
    ///     Spec «Пропуск значимых данных» and design.md, decision 4: after a downtime the window of the exit of a trigger seen
    ///     late is not opened again — no book is asked and the result is short of data.
    /// </summary>
    [Test]
    public async Task After_a_downtime_the_window_of_the_exit_is_not_opened_again()
    {
        var bench = new CandidateBench();
        Idea idea = await Open(bench);
        bench.Minutes("BTCUSDT", Noon, 30, open => open == Noon.AddMinutes(10) ? (100.6m, 97.5m) : null);
        int asked = bench.Books.Requests.Count;

        await bench.At(Noon.AddMinutes(30), bench.Worker());

        CandidateAttempt attempt = await bench.Attempt(idea.Id);
        Assert.That((attempt.State, attempt.ReasonCode, attempt.ExitReason, attempt.TriggerAt, attempt.ExitPrice, attempt.Net),
            Is.EqualTo((CandidateAttemptState.Insufficient, "exit-window", ExitReason.Stop, (DateTimeOffset?)Noon.AddMinutes(11), (decimal?)null, (decimal?)null)));
        Assert.That(bench.Books.Requests, Has.Count.EqualTo(asked));
    }

    /// <summary>
    ///     Spec «Просроченное решение после простоя»: an event decided after the limit of age is skipped without a book.
    /// </summary>
    [Test]
    public async Task An_event_decided_after_a_downtime_is_stale_and_asks_no_book()
    {
        var bench = new CandidateBench();
        Idea idea = await bench.Born(Noon.AddSeconds(5));
        bench.Books.Set("BTCUSDT", 100.00m, 100.02m);

        await bench.At(Noon.AddMinutes(3), bench.Worker());

        Assert.That(((await bench.Event(idea.Id)).Decision, (await bench.Event(idea.Id)).ReasonCode), Is.EqualTo((CandidateDecision.Skipped, "idea-stale")));
        Assert.That((bench.Books.Requests.Count, await Count("candidate_attempts")), Is.EqualTo((0, 0)));
    }

    /// <summary>
    ///     Spec «Пилот отключён с активными позициями»: a Worker with the pilot off takes no new decision but finishes the open
    ///     position by the profile it was admitted with.
    /// </summary>
    [Test]
    public async Task A_pilot_switched_off_finishes_its_positions_and_admits_nothing_new()
    {
        var bench = new CandidateBench();
        Idea open = await Open(bench);
        Idea fresh = await bench.Born(Noon.AddMinutes(5).AddSeconds(5), symbol: "ETHUSDT", moment: Noon.AddMinutes(5));
        bench.Books.Set("ETHUSDT", 100.00m, 100.02m);
        bench.Minutes("BTCUSDT", Noon, 12, minute => minute == Noon.AddMinutes(10) ? (103.2m, 100.4m) : null);
        bench.Books.Set("BTCUSDT", 103.10m, 103.12m);
        CandidateProcessor off = bench.Worker(Pilot(settings => settings.Enabled = false));

        await bench.At(Noon.AddMinutes(11).AddSeconds(30), off);

        Assert.That((await bench.Attempt(open.Id)).State, Is.EqualTo(CandidateAttemptState.Closed));
        Assert.That(((await bench.Event(fresh.Id)).Decision, (await bench.Event(fresh.Id)).ReasonCode), Is.EqualTo((CandidateDecision.Skipped, "pilot-off")));
        Assert.That(bench.Books.Requests.Select(request => request.Symbol), Has.No.Member("ETHUSDT"));
    }

    /// <summary>
    ///     Spec «Выключенный пилот»: a Worker with the default section asks nothing of the exchange and writes nothing.
    /// </summary>
    [Test]
    public async Task The_default_pilot_asks_nothing_and_writes_nothing()
    {
        var bench = new CandidateBench();
        CandidateProcessor worker = bench.Worker(new CandidateSettings());

        await bench.At(Noon.AddMinutes(1), worker);

        Assert.That((bench.Books.Requests.Count, bench.Bybit.Calls.Count, bench.Market.Reads), Is.EqualTo((0, 0, 0)));
        Assert.That((await Count("candidate_profiles"), await Count("candidate_events")), Is.EqualTo((0, 0)));
    }

    /// <summary>
    ///     The limit of requests of the exchange pauses the requests; the decision waits while the idea is fresh.
    /// </summary>
    [Test]
    public async Task A_refusal_for_the_limit_of_requests_puts_the_decision_off_while_the_idea_is_fresh()
    {
        var bench = new CandidateBench(settings => settings.LimitPause = TimeSpan.FromSeconds(10));
        Idea idea = await bench.Born(Noon.AddSeconds(5));
        bench.Books.Set("BTCUSDT", 100.00m, 100.02m);
        bench.Books.Limited = true;
        CandidateProcessor worker = bench.Worker();

        await bench.At(Noon.AddSeconds(8), worker);
        Assert.That((await bench.Event(idea.Id)).Decision, Is.EqualTo(CandidateDecision.Pending));
        await bench.At(Noon.AddSeconds(12), worker);
        Assert.That(bench.Books.Requests, Has.Count.EqualTo(1), "paused for 10 s");

        bench.Books.Limited = false;
        await bench.At(Noon.AddSeconds(19), worker);
        Assert.That((await bench.Event(idea.Id)).ReasonCode, Is.EqualTo("admitted"));
    }

    /// <summary>
    ///     Task 2.4: an idea that closed before the virtual entry gives no position.
    /// </summary>
    [Test]
    public async Task An_idea_closed_before_the_entry_gives_no_position()
    {
        var bench = new CandidateBench();
        Idea idea = await bench.Born(Noon.AddSeconds(5));
        bench.Books.Set("BTCUSDT", 100.00m, 100.02m);
        CandidateProcessor worker = bench.Worker();
        await bench.At(Noon.AddSeconds(8), worker);
        idea.State = ProfitFox.Domain.Entities.Ideas.Enums.IdeaState.Closed;
        await bench.Ideas.SaveAsync(idea, CancellationToken.None);

        await bench.At(Noon.AddSeconds(11), worker);

        CandidateAttempt attempt = await bench.Attempt(idea.Id);
        Assert.That((attempt.State, attempt.ReasonCode, attempt.EntryPrice), Is.EqualTo((CandidateAttemptState.Unfilled, "idea-closed", (decimal?)null)));
    }

    /// <summary>
    ///     Task 3.2: a price that gaps through the stop exits at the book after the trigger, not at the level; a window of the
    ///     exit with no book for the quantity leaves the position short of data.
    /// </summary>
    [Test]
    public async Task A_gap_through_the_stop_exits_at_the_book_and_a_window_without_quotes_has_no_result()
    {
        var bench = new CandidateBench();
        Idea[] opened = await Open(bench, "BTCUSDT", "ETHUSDT");
        bench.Minutes("BTCUSDT", Noon, 12, open => open == Noon.AddMinutes(10) ? (100.6m, 96.5m) : null);
        bench.Minutes("ETHUSDT", Noon, 12, open => open == Noon.AddMinutes(10) ? (100.6m, 96.5m) : null);
        bench.Books.Set("BTCUSDT", 96.80m, 96.82m);
        bench.Books.Set("ETHUSDT", 96.80m, 96.82m, size: 0.4m);
        CandidateProcessor worker = bench.Worker();

        await bench.At(Noon.AddMinutes(11).AddSeconds(20), worker);
        CandidateAttempt gapped = await bench.Attempt(opened[0].Id);
        Assert.That((gapped.State, gapped.ExitReason, gapped.ExitPrice), Is.EqualTo((CandidateAttemptState.Closed, ExitReason.Stop, (decimal?)96.80m)));
        Assert.That(gapped.NetR, Is.LessThan(-1m), "worse than the stop of 98");
        Assert.That((await bench.Attempt(opened[1].Id)).State, Is.EqualTo(CandidateAttemptState.Open), "0.8 over two levels of the bids is not 0.99");

        await bench.At(Noon.AddMinutes(13), worker);
        await bench.At(Noon.AddMinutes(14).AddSeconds(1), worker);

        CandidateAttempt thin = await bench.Attempt(opened[1].Id);
        Assert.That((thin.State, thin.ReasonCode, thin.ExitPrice, thin.Net), Is.EqualTo((CandidateAttemptState.Insufficient, "exit-window", (decimal?)null, (decimal?)null)));
    }

    /// <summary>
    ///     Review finding 1: a Worker with the pilot off leaves a fresh group to a Worker with it on and writes «Пилот выключен»
    ///     only once no Worker could admit it any more.
    /// </summary>
    [Test]
    public async Task A_Worker_with_the_pilot_off_leaves_a_fresh_group_to_one_with_it_on()
    {
        var bench = new CandidateBench();
        Idea idea = await bench.Born(Noon.AddSeconds(5));
        bench.Books.Set("BTCUSDT", 100.00m, 100.02m);
        CandidateProcessor off = bench.Worker(Pilot(settings => settings.Enabled = false));

        await bench.At(Noon.AddSeconds(8), off);
        Assert.That((await bench.Event(idea.Id)).Decision, Is.EqualTo(CandidateDecision.Pending));

        await bench.At(Noon.AddSeconds(9), bench.Worker());
        Assert.That((await bench.Event(idea.Id)).ReasonCode, Is.EqualTo("admitted"));

        Idea stale = await bench.Born(Noon.AddMinutes(5).AddSeconds(5), symbol: "ETHUSDT", moment: Noon.AddMinutes(5));
        await bench.At(Noon.AddMinutes(6), off);
        Assert.That((await bench.Event(stale.Id)).Decision, Is.EqualTo(CandidateDecision.Pending), "still fresh");
        await bench.At(Noon.AddMinutes(7).AddSeconds(1), off);
        Assert.That((await bench.Event(stale.Id)).ReasonCode, Is.EqualTo("pilot-off"));
    }

    /// <summary>
    ///     Review finding 5: a pair that settles every hour needs its payment of 13:00 for a position from 12:00 to 13:30;
    ///     without it the result is short of data, as with eight hours.
    /// </summary>
    [Test]
    public async Task A_pair_of_an_hourly_funding_needs_its_hourly_payment()
    {
        var bench = new CandidateBench();
        bench.Bybit.Pair("BTCUSDT", 100, step: 0.01m, minQuantity: 0.01m, minNotional: 5m, funding: TimeSpan.FromHours(1));
        Idea idea = await Open(bench);
        Assert.That((await bench.Attempt(idea.Id)).FundingInterval, Is.EqualTo(TimeSpan.FromHours(1)));
        bench.Minutes("BTCUSDT", Noon, 95, open => open == Noon.AddMinutes(89) ? (103.2m, 100.4m) : null);
        bench.Books.Set("BTCUSDT", 103.10m, 103.12m);
        CandidateProcessor worker = bench.Worker();

        await bench.At(Noon.AddMinutes(90).AddSeconds(20), worker);
        CandidateAttempt waiting = await bench.Attempt(idea.Id);
        Assert.That((waiting.State, waiting.ExitReason, waiting.ExitPrice), Is.EqualTo((CandidateAttemptState.Open, ExitReason.Target, (decimal?)103.10m)), "the payment of 13:00 may still come");

        await bench.At(Noon.AddMinutes(100).AddSeconds(30), worker);
        Assert.That(((await bench.Attempt(idea.Id)).State, (await bench.Attempt(idea.Id)).ReasonCode), Is.EqualTo((CandidateAttemptState.Insufficient, "funding-gap")));
    }

    // An open position of a long idea on the pair entered at 100.03 at 12:00:11.
    private static async Task<Idea> Open(CandidateBench bench)
    {
        return (await Open(bench, "BTCUSDT"))[0];
    }

    private static async Task<Idea[]> Open(CandidateBench bench, params string[] symbols)
    {
        List<Idea> ideas = [];
        foreach (string symbol in symbols)
        {
            ideas.Add(await bench.Born(Noon.AddSeconds(5), symbol: symbol));
            bench.Books.Set(symbol, 100.00m, 100.02m);
        }

        CandidateProcessor worker = bench.Worker();
        await bench.At(Noon.AddSeconds(8), worker);
        foreach (string symbol in symbols)
        {
            bench.Books.Set(symbol, 100.01m, 100.03m);
        }

        await bench.At(Noon.AddSeconds(11), worker);
        foreach (Idea idea in ideas)
        {
            Assert.That((await bench.Attempt(idea.Id)).State, Is.EqualTo(CandidateAttemptState.Open));
        }

        return [.. ideas];
    }
}
