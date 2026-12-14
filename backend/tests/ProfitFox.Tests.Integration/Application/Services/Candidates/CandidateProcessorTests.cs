using Dapper;

using ProfitFox.Application.Services.Candidates;
using ProfitFox.Domain.Entities.Candidates;
using ProfitFox.Domain.Entities.Candidates.Enums;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

using static ProfitFox.Tests.Integration.Application.Services.Candidates.CandidateBench;

namespace ProfitFox.Tests.Integration.Application.Services.Candidates;

/// <summary>
///     Change add-idea-candidate-shadow, tasks 2.1–2.4, 3.1–3.3, and change use-live-book-in-candidate-pilot, tasks 1.2, 3.1,
///     3.2 and 4.2–4.4: the pilot from the birth of an idea to its virtual result on the test database and a fake public
///     market — the group and its decision, the subscription of the pair, the virtual entry by the live book after the delay,
///     the trade at the stop or the target, the exit by the book right after it, the closed minutes where the trades were not
///     seen and the result with fees and funding — with a second Worker and a restart in the middle, the limit of the day, the
///     data that is missing, a break of the socket and a pilot switched off. No order, no key.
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
    ///     Spec «Корректный виртуальный вход», «Повтор после смены Worker», «Два уровня в одной минуте»: two Workers decide the
    ///     group at once and enter at once, then stop; a third one after the restart checks the downtime by the closed minutes,
    ///     follows the trades and exits by the first trade at the target with the book right after it: one decision, one place
    ///     of the day, one attempt, one entry and one result, and the exchange heard only public reads.
    /// </summary>
    [Test]
    public async Task An_idea_goes_from_its_birth_to_a_virtual_result_once_across_Workers_and_a_restart()
    {
        var bench = new CandidateBench();
        Idea idea = await bench.Born(Noon.AddSeconds(5));
        CandidateProcessor first = bench.Worker();
        CandidateProcessor second = bench.Worker();
        bench.Live.Set("BTCUSDT", 100.00m, 100.02m);

        await bench.At(Noon.AddSeconds(6), first, second);
        Assert.That((await bench.Event(idea.Id)).Decision, Is.EqualTo(CandidateDecision.Pending), "the window of the group ends at 12:00:07");

        await bench.At(Noon.AddSeconds(8), first, second);
        CandidateEvent decided = await bench.Event(idea.Id);
        CandidateAttempt waiting = await bench.Attempt(idea.Id);
        Assert.That((decided.Decision, decided.ReasonCode, decided.RepresentativeId), Is.EqualTo((CandidateDecision.Admitted, "admitted", (Guid?)idea.Id)));
        Assert.That((waiting.State, waiting.Quantity, waiting.StopPrice, waiting.TargetPrice, waiting.ReferencePrice, waiting.DueAt), Is.EqualTo((CandidateAttemptState.Waiting, 0.99m, 98m, 103m, 100m, Noon.AddSeconds(10))));
        Assert.That((waiting.DecisionBook!.BestBid, waiting.DecisionBook.BestAsk, waiting.DecisionBook.ReceivedAt), Is.EqualTo(((decimal?)100.00m, (decimal?)100.02m, Noon.AddSeconds(8))));
        Assert.That((await Count("candidate_groups"), await Count("candidate_attempts"), await bench.Candidates.UsedAsync(DateOnly.FromDateTime(Noon.UtcDateTime), CancellationToken.None)), Is.EqualTo((1, 1, 1)));

        bench.Live.Set("BTCUSDT", 100.01m, 100.03m);
        await bench.At(Noon.AddSeconds(11), first, second);
        CandidateAttempt open = await bench.Attempt(idea.Id);
        Assert.That((open.State, open.EntryPrice, open.EntryBest, open.EntryReceivedAt, open.WatchedUntil, open.FirstMinute), Is.EqualTo((CandidateAttemptState.Open, (decimal?)100.03m, (decimal?)100.03m, (DateTimeOffset?)Noon.AddSeconds(11), (DateTimeOffset?)Noon.AddSeconds(11), Noon.AddMinutes(1))));
        Assert.That(open.EntryBook!.BestAsk, Is.EqualTo(100.03m));

        // A restart: the Workers stop, a new one follows the position from what the journal holds.
        await first.DisposeAsync();
        await second.DisposeAsync();
        Assert.That(bench.Live.Open, Is.Empty, "a stopped Worker holds no subscription");
        CandidateProcessor restarted = bench.Worker();
        bench.Minutes("BTCUSDT", Noon, 15);
        await bench.At(Noon.AddMinutes(5).AddSeconds(30), restarted);
        Assert.That((await bench.Attempt(idea.Id)).WatchedUntil, Is.EqualTo(Noon.AddSeconds(11)), "the minute 12:05 of the downtime is not closed");
        await bench.At(Noon.AddMinutes(6).AddSeconds(5), restarted);
        Assert.That((await bench.Attempt(idea.Id)).WatchedUntil, Is.EqualTo(Noon.AddMinutes(6).AddSeconds(5)), "the downtime touched no level");

        bench.Live.Set("BTCUSDT", 103.10m, 103.12m, at: Noon.AddMinutes(7).AddSeconds(1));
        bench.Trade("BTCUSDT", 102.99m, Noon.AddMinutes(7));
        bench.Trade("BTCUSDT", 103.00m, Noon.AddMinutes(7).AddSeconds(1));
        bench.Trade("BTCUSDT", 97.00m, Noon.AddMinutes(7).AddSeconds(2));
        await bench.At(Noon.AddMinutes(7).AddSeconds(2), restarted);

        CandidateAttempt closed = await bench.Attempt(idea.Id);
        Assert.That((closed.State, closed.ExitReason, closed.Ambiguous, closed.TriggerAt, closed.TriggerPrice, closed.ExitPrice, closed.ExitReceivedAt),
            Is.EqualTo((CandidateAttemptState.Closed, ExitReason.Target, false, (DateTimeOffset?)Noon.AddMinutes(7).AddSeconds(1), (decimal?)103.00m, (decimal?)103.10m, (DateTimeOffset?)Noon.AddMinutes(7).AddSeconds(1))));
        Assert.That(closed.ExitBook!.BestBid, Is.EqualTo(103.10m));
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
        bench.Live.Set("BTCUSDT", 100.00m, 100.02m);
        bench.Live.Set("ETHUSDT", 100.00m, 100.02m);

        await bench.At(Noon.AddSeconds(8), bench.Worker());

        CandidateEvent duplicate = await bench.Event(lower.Id);
        Assert.That(((await bench.Event(higher.Id)).Decision, duplicate.Decision, duplicate.ReasonCode, duplicate.RepresentativeId, duplicate.AttemptId),
            Is.EqualTo((CandidateDecision.Admitted, CandidateDecision.Duplicate, "duplicate", (Guid?)higher.Id, (await bench.Event(higher.Id)).AttemptId)));
        Assert.That(((await bench.Event(ethLong.Id)).ReasonCode, (await bench.Event(ethShort.Id)).ReasonCode, (await bench.Event(ethShort.Id)).AttemptId), Is.EqualTo(("conflict", "conflict", (Guid?)null)));
    }

    /// <summary>
    ///     Change use-live-book-in-candidate-pilot, task 1.2 (spec «Несколько идей одной стороны»): two ideas of one combination
    ///     of «*» on one candle — the one with the higher score represents the group, though it came later.
    /// </summary>
    [Test]
    public async Task Two_ideas_of_one_combination_of_stars_are_represented_by_the_higher_score()
    {
        var bench = new CandidateBench(settings =>
        {
            settings.Symbols = ["*"];
            settings.Combos = [new CandidateComboSettings { StrategyId = "*", StrategyVersion = "*", Timeframe = "*", Side = "*" }];
        });
        await using (Npgsql.NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync("INSERT INTO label_weights (text, long_weight, short_weight) VALUES ('сильный', 2, 0)");
        }

        Idea plain = await bench.Born(Noon.AddSeconds(5), strategy: Guid.NewGuid(), version: 7);
        Idea strong = await bench.Born(Noon.AddSeconds(6), strategy: Guid.NewGuid(), version: 2, labels: ["сильный"]);
        bench.Live.Set("BTCUSDT", 100.00m, 100.02m);
        Assert.That((await bench.Event(strong.Id)).Score, Is.GreaterThan((await bench.Event(plain.Id)).Score));
        Assert.That(((await bench.Event(strong.Id)).Priority, (await bench.Event(plain.Id)).Priority), Is.EqualTo((0, 0)));

        await bench.At(Noon.AddSeconds(8), bench.Worker());

        CandidateEvent duplicate = await bench.Event(plain.Id);
        Assert.That(((await bench.Event(strong.Id)).Decision, duplicate.Decision, duplicate.RepresentativeId), Is.EqualTo((CandidateDecision.Admitted, CandidateDecision.Duplicate, (Guid?)strong.Id)));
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
        bench.Live.Set("BTCUSDT", 100.00m, 100.02m);
        CandidateProcessor worker = bench.Worker();
        await bench.At(Noon.AddSeconds(8), worker);

        Idea late = await bench.Born(Noon.AddSeconds(9), strategy: Other, version: 1);
        bench.Live.Set("BTCUSDT", 100.01m, 100.03m);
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
    ///     that then expires without a book keeps it until the next UTC day.
    /// </summary>
    [Test]
    public async Task The_last_place_of_the_day_goes_to_one_attempt_and_is_not_given_back()
    {
        var bench = new CandidateBench(settings => settings.MaxAttemptsPerUtcDay = 1);
        Idea btc = await bench.Born(Noon.AddSeconds(5));
        Idea eth = await bench.Born(Noon.AddSeconds(5), symbol: "ETHUSDT");
        bench.Live.Set("BTCUSDT", 100.00m, 100.02m);
        bench.Live.Set("ETHUSDT", 100.00m, 100.02m);
        CandidateProcessor worker = bench.Worker();

        await bench.At(Noon.AddSeconds(8), worker, bench.Worker());

        string?[] reasons = [(await bench.Event(btc.Id)).ReasonCode, (await bench.Event(eth.Id)).ReasonCode];
        Assert.That(reasons, Is.EquivalentTo(new[] { "admitted", "daily-limit" }));
        Assert.That((await Count("candidate_attempts"), await bench.Candidates.UsedAsync(new DateOnly(2026, 12, 2), CancellationToken.None)), Is.EqualTo((1, 1)));

        // No book after the delay: the attempt expires and keeps its place.
        bench.Live.Clear("BTCUSDT");
        bench.Live.Clear("ETHUSDT");
        await bench.At(Noon.AddSeconds(11), worker);
        Assert.That((await bench.Attempt(reasons[0] == "admitted" ? btc.Id : eth.Id)).ReasonCode, Is.EqualTo("book-unsynced"), "a subscription with no snapshot");
        await bench.At(Noon.AddSeconds(45), worker);
        CandidateAttempt expired = await bench.Attempt(reasons[0] == "admitted" ? btc.Id : eth.Id);
        Assert.That((expired.State, expired.ReasonCode, expired.Net), Is.EqualTo((CandidateAttemptState.Expired, "expired", (decimal?)null)));

        Idea again = await bench.Born(Noon.AddMinutes(15).AddSeconds(5), moment: Noon.AddMinutes(15));
        bench.Live.Set("BTCUSDT", 100.00m, 100.02m);
        await bench.At(Noon.AddMinutes(15).AddSeconds(8), worker);
        Assert.That((await bench.Event(again.Id)).ReasonCode, Is.EqualTo("daily-limit"));
        Assert.That(worker.Subscriptions, Is.Empty, "a day with no place needs no book");

        DateTimeOffset tomorrow = Noon.AddHours(12);
        Idea nextDay = await bench.Born(tomorrow.AddSeconds(5), moment: tomorrow);
        await bench.At(tomorrow.AddSeconds(8), worker);
        Assert.That((await bench.Event(nextDay.Id)).ReasonCode, Is.EqualTo("admitted"));
        Assert.That(await bench.Candidates.UsedAsync(new DateOnly(2026, 12, 3), CancellationToken.None), Is.EqualTo(1));
    }

    /// <summary>
    ///     Spec «Цена ухудшилась до исполнения»: a price moved against the side past the limit, or too little depth for the
    ///     quantity, ends the attempt unfilled with its reason, the book of that moment and no position.
    /// </summary>
    [Test]
    public async Task A_price_that_moved_or_a_thin_book_leaves_the_attempt_unfilled()
    {
        var bench = new CandidateBench();
        Idea moved = await bench.Born(Noon.AddSeconds(5));
        Idea thin = await bench.Born(Noon.AddSeconds(5), symbol: "ETHUSDT");
        bench.Live.Set("BTCUSDT", 100.00m, 100.02m);
        bench.Live.Set("ETHUSDT", 100.00m, 100.02m);
        CandidateProcessor worker = bench.Worker();
        await bench.At(Noon.AddSeconds(8), worker);

        bench.Live.Set("BTCUSDT", 100.49m, 100.50m);
        bench.Live.Set("ETHUSDT", 100.00m, 100.02m, size: 0.4m);
        await bench.At(Noon.AddSeconds(11), worker);

        CandidateAttempt adverse = await bench.Attempt(moved.Id);
        CandidateAttempt depth = await bench.Attempt(thin.Id);
        Assert.That((adverse.State, adverse.ReasonCode, adverse.EntryPrice, adverse.EntryBook!.BestAsk), Is.EqualTo((CandidateAttemptState.Unfilled, "adverse", (decimal?)null, (decimal?)100.50m)));
        Assert.That((depth.State, depth.ReasonCode, depth.EntryPrice), Is.EqualTo((CandidateAttemptState.Unfilled, "depth", (decimal?)null)));
    }

    /// <summary>
    ///     Change use-live-book-in-candidate-pilot, task 3.1 (spec «Подписка только на пары с работой»): no work, no
    ///     subscription; an event opens the subscription of its pair before its decision; the end of the position closes it a
    ///     minute later; a stopped Worker closes all.
    /// </summary>
    [Test]
    public async Task A_pair_is_followed_only_while_the_pilot_has_work_on_it()
    {
        var bench = new CandidateBench();
        CandidateProcessor worker = bench.Worker();
        await bench.At(Noon, worker);
        Assert.That((bench.Live.Opened, worker.Subscriptions), Is.EqualTo((Array.Empty<(string, DateTimeOffset)>(), Array.Empty<string>())));

        Idea idea = await bench.Born(Noon.AddSeconds(5));
        bench.Live.Set("BTCUSDT", 100.00m, 100.02m);
        await bench.At(Noon.AddSeconds(6), worker);
        Assert.That((bench.Live.Open, (await bench.Event(idea.Id)).Decision), Is.EqualTo((new[] { "BTCUSDT" }, CandidateDecision.Pending)), "open before the window of the group ends");

        await bench.At(Noon.AddSeconds(8), worker);
        bench.Live.Set("BTCUSDT", 100.01m, 100.03m);
        await bench.At(Noon.AddSeconds(11), worker);
        bench.Live.Set("BTCUSDT", 97.90m, 97.92m, at: Noon.AddMinutes(3));
        bench.Minutes("BTCUSDT", Noon, 5);
        bench.Trade("BTCUSDT", 98.00m, Noon.AddMinutes(3));
        await bench.At(Noon.AddMinutes(3).AddSeconds(1), worker);
        Assert.That(((await bench.Attempt(idea.Id)).State, (await bench.Attempt(idea.Id)).ExitReason), Is.EqualTo((CandidateAttemptState.Closed, ExitReason.Stop)));

        await bench.At(Noon.AddMinutes(4), worker);
        Assert.That(bench.Live.Open, Is.EqualTo(new[] { "BTCUSDT" }), "kept for a minute");
        await bench.At(Noon.AddMinutes(4).AddSeconds(2), worker);
        Assert.That((bench.Live.Open, bench.Live.Closed), Is.EqualTo((Array.Empty<string>(), new[] { ("BTCUSDT", Noon.AddMinutes(4).AddSeconds(2)) })));

        Idea again = await bench.Born(Noon.AddMinutes(10).AddSeconds(5), moment: Noon.AddMinutes(10));
        await bench.At(Noon.AddMinutes(10).AddSeconds(6), worker);
        Assert.That(bench.Live.Open, Is.EqualTo(new[] { "BTCUSDT" }));
        await worker.DisposeAsync();
        Assert.That(bench.Live.Open, Is.Empty, "a lost lease closes the subscriptions");
        Assert.That((await bench.Event(again.Id)).Decision, Is.EqualTo(CandidateDecision.Pending));
    }

    /// <summary>
    ///     Change use-live-book-in-candidate-pilot, task 3.1 (design.md, decision 2): a pair over the limit of subscriptions has
    ///     no book and waits while its idea is fresh, then gets «Стакан недоступен».
    /// </summary>
    [Test]
    public async Task A_pair_over_the_limit_of_subscriptions_has_no_book()
    {
        var bench = new CandidateBench(settings => settings.MaxSubscriptions = 1);
        Idea btc = await bench.Born(Noon.AddSeconds(5));
        Idea eth = await bench.Born(Noon.AddSeconds(6), symbol: "ETHUSDT");
        bench.Live.Set("BTCUSDT", 100.00m, 100.02m);
        bench.Live.Set("ETHUSDT", 100.00m, 100.02m);
        CandidateProcessor worker = bench.Worker();

        await bench.At(Noon.AddSeconds(8), worker);
        Assert.That(((await bench.Event(btc.Id)).ReasonCode, (await bench.Event(eth.Id)).Decision, bench.Live.Open), Is.EqualTo(("admitted", CandidateDecision.Pending, new[] { "BTCUSDT" })));

        await bench.At(Noon.AddMinutes(1).AddSeconds(56), worker);
        Assert.That(((await bench.Event(eth.Id)).Decision, (await bench.Event(eth.Id)).ReasonCode), Is.EqualTo((CandidateDecision.Skipped, "book-unavailable")));
        Assert.That(bench.Live.Opened.Select(opened => opened.Symbol), Has.No.Member("ETHUSDT"));
    }

    /// <summary>
    ///     Change use-live-book-in-candidate-pilot, task 3.2 (spec «Книга тихой пары остаётся годной», «Разрыв подписки»,
    ///     «Виртуальный вход»): a book that has not changed for ten minutes decides and enters; after a lost connection, and after
    ///     a break of its numbers, there is no decision until a new snapshot; the books of the decision and the entry are kept with
    ///     25 levels a side of the 30 the pair has.
    /// </summary>
    [Test]
    public async Task A_quiet_book_is_fit_a_broken_one_is_not_and_the_books_of_the_moments_are_kept()
    {
        var bench = new CandidateBench();
        DateTimeOffset candle = Noon.AddMinutes(10);
        bench.Live.Set("BTCUSDT", [.. Enumerable.Range(0, 30).Select(index => new BookLevel(100.00m - index * 0.01m, 1))], [.. Enumerable.Range(0, 30).Select(index => new BookLevel(100.02m + index * 0.01m, 1))]);
        Idea idea = await bench.Born(candle.AddSeconds(5), moment: candle);
        CandidateProcessor worker = bench.Worker();
        await bench.At(candle.AddSeconds(6), worker);

        bench.Live.Drop("BTCUSDT");
        await bench.At(candle.AddSeconds(8), worker);
        Assert.That((await bench.Event(idea.Id)).Decision, Is.EqualTo(CandidateDecision.Pending), "no decision while the connection is lost");
        bench.Live.Restore("BTCUSDT");
        bench.Live.Unsync("BTCUSDT");
        await bench.At(candle.AddSeconds(9), worker);
        Assert.That((await bench.Event(idea.Id)).Decision, Is.EqualTo(CandidateDecision.Pending), "no decision until a new snapshot");

        bench.Live.Resync("BTCUSDT");
        await bench.At(candle.AddSeconds(10), worker);
        CandidateAttempt waiting = await bench.Attempt(idea.Id);
        Assert.That((waiting.DecisionBookAt, waiting.DecisionBook!.Bids.Count, waiting.DecisionBook.Asks.Count, waiting.DecisionBook.ReceivedAt), Is.EqualTo(((DateTimeOffset?)Noon, 25, 25, candle.AddSeconds(10))));

        await bench.At(candle.AddSeconds(12), worker);
        CandidateAttempt open = await bench.Attempt(idea.Id);
        Assert.That((open.State, open.EntryPrice, open.EntryExchangeAt, open.EntryBook!.Bids.Count, open.EntryBook.Asks.Count, open.EntryBook.Asks[24]),
            Is.EqualTo((CandidateAttemptState.Open, (decimal?)100.02m, (DateTimeOffset?)Noon, 25, 25, new BookLevel(100.26m, 1))), "the book last changed ten minutes before");
    }

    /// <summary>
    ///     Change use-live-book-in-candidate-pilot, task 4.2 (spec «Завершение виртуальной позиции»): the stop of a long and the
    ///     target of a short go off by the first trade at the level, after the entry and before the end; the exit is priced by
    ///     the book of the other side right after it.
    /// </summary>
    [Test]
    public async Task The_stop_of_a_long_and_the_target_of_a_short_go_off_by_a_trade()
    {
        var bench = new CandidateBench();
        Idea btc = await bench.Born(Noon.AddSeconds(5));
        Idea eth = await bench.Born(Noon.AddSeconds(5), symbol: "ETHUSDT", strategy: Other, version: 1, side: EntrySide.Short);
        CandidateProcessor worker = await Enter(bench, "BTCUSDT", "ETHUSDT");
        CandidateAttempt @short = await bench.Attempt(eth.Id);
        Assert.That((@short.Side, @short.Quantity, @short.StopPrice, @short.TargetPrice, @short.EntryPrice), Is.EqualTo((EntrySide.Short, 1.00m, 102m, 97m, (decimal?)100.01m)));
        bench.Minutes("BTCUSDT", Noon, 10);
        bench.Minutes("ETHUSDT", Noon, 10);

        bench.Live.Set("BTCUSDT", 97.95m, 97.97m, at: Noon.AddMinutes(3).AddSeconds(1));
        bench.Live.Set("ETHUSDT", 96.98m, 97.00m, at: Noon.AddMinutes(3).AddSeconds(2));
        bench.Trade("BTCUSDT", 98.01m, Noon.AddMinutes(3));
        bench.Trade("ETHUSDT", 97.01m, Noon.AddMinutes(3));
        bench.Trade("BTCUSDT", 98.00m, Noon.AddMinutes(3).AddSeconds(1));
        bench.Trade("ETHUSDT", 96.99m, Noon.AddMinutes(3).AddSeconds(2));
        await bench.At(Noon.AddMinutes(3).AddSeconds(3), worker);

        CandidateAttempt stopped = await bench.Attempt(btc.Id);
        CandidateAttempt reached = await bench.Attempt(eth.Id);
        Assert.That((stopped.State, stopped.ExitReason, stopped.TriggerAt, stopped.TriggerPrice, stopped.ExitPrice), Is.EqualTo((CandidateAttemptState.Closed, ExitReason.Stop, (DateTimeOffset?)Noon.AddMinutes(3).AddSeconds(1), (decimal?)98.00m, (decimal?)97.95m)));
        Assert.That((reached.State, reached.ExitReason, reached.TriggerAt, reached.TriggerPrice, reached.ExitPrice), Is.EqualTo((CandidateAttemptState.Closed, ExitReason.Target, (DateTimeOffset?)Noon.AddMinutes(3).AddSeconds(2), (decimal?)96.99m, (decimal?)97.00m)));
        Assert.That(reached.Gross, Is.EqualTo((100.01m - 97.00m) * 1.00m), "a short buys back the asks");
    }

    /// <summary>
    ///     Change use-live-book-in-candidate-pilot, task 4.2 (spec «Два уровня в одной минуте»): the target and then the stop
    ///     traded in one minute — the first trade decides, and the exit is not ambiguous.
    /// </summary>
    [Test]
    public async Task Both_levels_in_one_minute_exit_by_the_first_trade()
    {
        var bench = new CandidateBench();
        Idea idea = await bench.Born(Noon.AddSeconds(5));
        CandidateProcessor worker = await Enter(bench, "BTCUSDT");
        bench.Minutes("BTCUSDT", Noon, 10, open => open == Noon.AddMinutes(5) ? (103.2m, 97.5m) : null);
        bench.Live.Set("BTCUSDT", 103.05m, 103.07m, at: Noon.AddMinutes(5).AddSeconds(10));

        bench.Trade("BTCUSDT", 103.01m, Noon.AddMinutes(5).AddSeconds(10));
        bench.Live.Set("BTCUSDT", 97.40m, 97.42m);
        bench.Trade("BTCUSDT", 97.50m, Noon.AddMinutes(5).AddSeconds(20));
        await bench.At(Noon.AddMinutes(5).AddSeconds(21), worker);

        CandidateAttempt closed = await bench.Attempt(idea.Id);
        Assert.That((closed.State, closed.ExitReason, closed.Ambiguous, closed.TriggerAt, closed.ExitPrice), Is.EqualTo((CandidateAttemptState.Closed, ExitReason.Target, false, (DateTimeOffset?)Noon.AddMinutes(5).AddSeconds(10), (decimal?)103.05m)));
    }

    /// <summary>
    ///     Change use-live-book-in-candidate-pilot, task 4.2: a book not fit at the trade prices the exit by the first fit book
    ///     within the window of the exit; one that never fits the quantity in the window, or a gap through the stop priced
    ///     worse than the stop, gives no result or a loss worse than one R.
    /// </summary>
    [Test]
    public async Task A_book_not_fit_at_the_trigger_waits_for_the_first_fit_one_in_the_window()
    {
        var bench = new CandidateBench();
        Idea btc = await bench.Born(Noon.AddSeconds(5));
        Idea eth = await bench.Born(Noon.AddSeconds(5), symbol: "ETHUSDT");
        CandidateProcessor worker = await Enter(bench, "BTCUSDT", "ETHUSDT");
        bench.Minutes("BTCUSDT", Noon, 12);
        bench.Minutes("ETHUSDT", Noon, 12);

        bench.Live.Unsync("BTCUSDT");
        bench.Live.Set("ETHUSDT", 96.80m, 96.82m, size: 0.4m);
        bench.Trade("BTCUSDT", 97.00m, Noon.AddMinutes(3));
        bench.Trade("ETHUSDT", 96.50m, Noon.AddMinutes(3));
        await bench.At(Noon.AddMinutes(3).AddSeconds(1), worker);
        CandidateAttempt waiting = await bench.Attempt(btc.Id);
        Assert.That((waiting.State, waiting.ExitReason, waiting.TriggerAt, waiting.ExitPrice), Is.EqualTo((CandidateAttemptState.Open, ExitReason.Stop, (DateTimeOffset?)Noon.AddMinutes(3), (decimal?)null)));

        bench.Live.Resync("BTCUSDT");
        bench.Live.Set("BTCUSDT", 96.80m, 96.82m);
        await bench.At(Noon.AddMinutes(4), worker);
        CandidateAttempt gapped = await bench.Attempt(btc.Id);
        Assert.That((gapped.State, gapped.ExitPrice, gapped.ExitReceivedAt), Is.EqualTo((CandidateAttemptState.Closed, (decimal?)96.80m, (DateTimeOffset?)Noon.AddMinutes(4))));
        Assert.That(gapped.NetR, Is.LessThan(-1m), "worse than the stop of 98");
        Assert.That((await bench.Attempt(eth.Id)).State, Is.EqualTo(CandidateAttemptState.Open), "0.8 over two levels of the bids is not 0.99");

        await bench.At(Noon.AddMinutes(6), worker);
        await bench.At(Noon.AddMinutes(6).AddSeconds(1), worker);
        CandidateAttempt thin = await bench.Attempt(eth.Id);
        Assert.That((thin.State, thin.ReasonCode, thin.ExitReason, thin.ExitPrice, thin.Net), Is.EqualTo((CandidateAttemptState.Insufficient, "exit-window", ExitReason.Stop, (decimal?)null, (decimal?)null)));
    }

    /// <summary>
    ///     Spec «Выход по сроку», «Пропуск значимых данных»: with the trades seen up to the end the position exits by time at
    ///     the book; a settlement of funding inside the position with its payment gives the result with the funding, one
    ///     without it is short of data once the wait is over.
    /// </summary>
    [Test]
    public async Task The_end_exits_by_time_with_the_funding_paid_or_short_of_it()
    {
        var bench = new CandidateBench();
        Idea paid = await bench.Born(Noon.AddSeconds(5));
        Idea unpaid = await bench.Born(Noon.AddSeconds(5), symbol: "ETHUSDT");
        CandidateProcessor worker = await Enter(bench, "BTCUSDT", "ETHUSDT");
        DateTimeOffset end = Noon.AddHours(4);
        bench.Minutes("BTCUSDT", Noon, 240);
        bench.Minutes("ETHUSDT", Noon, 240);
        bench.Market.Pay("BTCUSDT", end, 0.0001m);
        bench.Trade("BTCUSDT", 100.4m, end.AddSeconds(-30));
        bench.Trade("BTCUSDT", 103.5m, end.AddSeconds(1));
        bench.Live.Set("BTCUSDT", 100.40m, 100.42m);
        bench.Live.Set("ETHUSDT", 100.40m, 100.42m);

        await bench.At(end.AddSeconds(5), worker);

        CandidateAttempt closed = await bench.Attempt(paid.Id);
        Assert.That((closed.State, closed.ExitReason, closed.TriggerAt, closed.TriggerPrice, closed.ExitPrice, closed.WatchedUntil), Is.EqualTo((CandidateAttemptState.Closed, ExitReason.Time, (DateTimeOffset?)end, (decimal?)null, (decimal?)100.40m, (DateTimeOffset?)end)));
        Assert.That(closed.Funding, Is.EqualTo(-0.0001m * 0.99m * 100.03m), "a long pays a positive rate on the entry notional");
        CandidateAttempt waiting = await bench.Attempt(unpaid.Id);
        Assert.That((waiting.State, waiting.ExitReason, waiting.ExitPrice), Is.EqualTo((CandidateAttemptState.Open, ExitReason.Time, (decimal?)100.40m)), "the payment may still come");

        await bench.At(end.AddMinutes(10).AddSeconds(10), worker);

        CandidateAttempt insufficient = await bench.Attempt(unpaid.Id);
        Assert.That((insufficient.State, insufficient.ReasonCode, insufficient.Net, insufficient.Funding), Is.EqualTo((CandidateAttemptState.Insufficient, "funding-gap", (decimal?)null, (decimal?)null)));
    }

    /// <summary>
    ///     Change use-live-book-in-candidate-pilot, task 4.4 (spec «Пропуск значимых данных»): a lost connection leaves the
    ///     trades seen up to the loss; once back, the closed minutes of the break are checked — clean ones go on, one at a level
    ///     ends short of data — and minutes that never come end it short of minutes after the wait.
    /// </summary>
    [Test]
    public async Task A_break_of_the_trades_is_checked_by_the_closed_minutes()
    {
        var bench = new CandidateBench();
        Idea clean = await bench.Born(Noon.AddSeconds(5));
        Idea touched = await bench.Born(Noon.AddSeconds(5), symbol: "ETHUSDT");
        CandidateProcessor worker = await Enter(bench, "BTCUSDT", "ETHUSDT");
        bench.Minutes("BTCUSDT", Noon, 6);
        bench.Minutes("ETHUSDT", Noon, 6, open => open == Noon.AddMinutes(3) ? (100.6m, 97.9m) : null);
        await bench.At(Noon.AddMinutes(2), worker);
        Assert.That((await bench.Attempt(clean.Id)).WatchedUntil, Is.EqualTo(Noon.AddMinutes(2)));

        bench.Time.SetUtcNow(Noon.AddMinutes(2).AddSeconds(10));
        bench.Live.Drop("BTCUSDT");
        bench.Live.Drop("ETHUSDT");
        bench.Trade("ETHUSDT", 97.9m, Noon.AddMinutes(3).AddSeconds(5));
        await bench.At(Noon.AddMinutes(3).AddSeconds(30), worker);
        Assert.That((await bench.Attempt(clean.Id)).WatchedUntil, Is.EqualTo(Noon.AddMinutes(2)), "nothing seen while the connection is lost");

        bench.Time.SetUtcNow(Noon.AddMinutes(4).AddSeconds(30));
        bench.Live.Restore("BTCUSDT");
        bench.Live.Restore("ETHUSDT");
        await bench.At(Noon.AddMinutes(4).AddSeconds(40), worker);
        Assert.That(((await bench.Attempt(clean.Id)).State, (await bench.Attempt(clean.Id)).WatchedUntil), Is.EqualTo((CandidateAttemptState.Open, (DateTimeOffset?)Noon.AddMinutes(2))), "the minute 12:04 is not closed");

        await bench.At(Noon.AddMinutes(5).AddSeconds(5), worker);
        Assert.That(((await bench.Attempt(clean.Id)).State, (await bench.Attempt(clean.Id)).WatchedUntil), Is.EqualTo((CandidateAttemptState.Open, (DateTimeOffset?)Noon.AddMinutes(5).AddSeconds(5))));
        CandidateAttempt insufficient = await bench.Attempt(touched.Id);
        Assert.That((insufficient.State, insufficient.ReasonCode, insufficient.ExitReason, insufficient.Net), Is.EqualTo((CandidateAttemptState.Insufficient, "touch-in-gap", ExitReason.None, (decimal?)null)));

        // A second break whose minutes never come.
        bench.Time.SetUtcNow(Noon.AddMinutes(6));
        bench.Live.Drop("BTCUSDT");
        bench.Time.SetUtcNow(Noon.AddMinutes(8));
        bench.Live.Restore("BTCUSDT");
        await bench.At(Noon.AddMinutes(9), worker);
        Assert.That((await bench.Attempt(clean.Id)).State, Is.EqualTo(CandidateAttemptState.Open), "the minutes may still come");
        await bench.At(Noon.AddMinutes(19).AddSeconds(1), worker);
        Assert.That(((await bench.Attempt(clean.Id)).State, (await bench.Attempt(clean.Id)).ReasonCode), Is.EqualTo((CandidateAttemptState.Insufficient, "minutes-gap")));
    }

    /// <summary>
    ///     Change use-live-book-in-candidate-pilot, task 4.4: a Worker restarted in the middle of a position checks its downtime
    ///     by the closed minutes; a level touched while nobody watched ends it short of data and prices no exit.
    /// </summary>
    [Test]
    public async Task A_level_touched_while_the_Worker_was_down_leaves_the_position_short_of_data()
    {
        var bench = new CandidateBench();
        Idea idea = await bench.Born(Noon.AddSeconds(5));
        CandidateProcessor worker = await Enter(bench, "BTCUSDT");
        await worker.DisposeAsync();
        bench.Minutes("BTCUSDT", Noon, 30, open => open == Noon.AddMinutes(10) ? (100.6m, 97.5m) : null);
        bench.Live.Set("BTCUSDT", 97.40m, 97.42m);

        CandidateProcessor restarted = bench.Worker();
        await bench.At(Noon.AddMinutes(30), restarted);
        Assert.That((await bench.Attempt(idea.Id)).State, Is.EqualTo(CandidateAttemptState.Open), "the first pass follows the position before it subscribes");
        await bench.At(Noon.AddMinutes(30).AddSeconds(1), restarted);

        CandidateAttempt attempt = await bench.Attempt(idea.Id);
        Assert.That((attempt.State, attempt.ReasonCode, attempt.ExitReason, attempt.TriggerAt, attempt.ExitPrice, attempt.Net),
            Is.EqualTo((CandidateAttemptState.Insufficient, "touch-in-gap", ExitReason.None, (DateTimeOffset?)null, (decimal?)null, (decimal?)null)));
    }

    /// <summary>
    ///     Design.md, risks: a trade lost without a break of the connection — a closed minute before the minute of the trigger
    ///     touched a level the trades never showed — ends the position short of data.
    /// </summary>
    [Test]
    public async Task A_minute_before_the_trigger_at_a_level_no_trade_showed_leaves_the_position_short_of_data()
    {
        var bench = new CandidateBench();
        Idea idea = await bench.Born(Noon.AddSeconds(5));
        CandidateProcessor worker = await Enter(bench, "BTCUSDT");
        bench.Minutes("BTCUSDT", Noon, 10, open => open == Noon.AddMinutes(4) ? (100.6m, 97.9m) : null);
        bench.Live.Set("BTCUSDT", 103.10m, 103.12m, at: Noon.AddMinutes(8));

        bench.Trade("BTCUSDT", 103.05m, Noon.AddMinutes(8));
        await bench.At(Noon.AddMinutes(8).AddSeconds(1), worker);

        CandidateAttempt attempt = await bench.Attempt(idea.Id);
        Assert.That((attempt.State, attempt.ReasonCode, attempt.ExitReason, attempt.ExitPrice, attempt.Net), Is.EqualTo((CandidateAttemptState.Insufficient, "touch-in-gap", ExitReason.Target, (decimal?)103.10m, (decimal?)null)));
    }

    /// <summary>
    ///     Review finding 1: the watch counts the trades by the order of the stream, not by the clocks — a trade the stream gave
    ///     before the entry does not trigger though Bybit stamps it after the entry, and the first trade after the entry does
    ///     though Bybit stamps it 3 s before.
    /// </summary>
    [Test]
    public async Task The_watch_follows_the_order_of_the_stream_whatever_the_clock_of_the_exchange()
    {
        var bench = new CandidateBench();
        Idea idea = await bench.Born(Noon.AddSeconds(5));
        bench.Live.Set("BTCUSDT", 100.00m, 100.02m);
        CandidateProcessor worker = bench.Worker();
        await bench.At(Noon.AddSeconds(8), worker);
        bench.Time.SetUtcNow(Noon.AddSeconds(10));
        bench.Live.Trade("BTCUSDT", 97.50m, Noon.AddSeconds(15));
        bench.Live.Set("BTCUSDT", 100.01m, 100.03m);
        await bench.At(Noon.AddSeconds(11), worker);
        Assert.That((await bench.Attempt(idea.Id)).State, Is.EqualTo(CandidateAttemptState.Open));

        bench.Time.SetUtcNow(Noon.AddSeconds(12));
        bench.Live.Set("BTCUSDT", 103.40m, 103.42m, at: Noon.AddSeconds(8));
        bench.Live.Trade("BTCUSDT", 103.50m, Noon.AddSeconds(8));
        await bench.At(Noon.AddSeconds(13), worker);

        CandidateAttempt closed = await bench.Attempt(idea.Id);
        Assert.That((closed.State, closed.ExitReason, closed.TriggerAt, closed.TriggerPrice, closed.ExitPrice), Is.EqualTo((CandidateAttemptState.Closed, ExitReason.Target, (DateTimeOffset?)Noon.AddSeconds(8), (decimal?)103.50m, (decimal?)103.40m)));
    }

    /// <summary>
    ///     Review finding 2: the book and the trades are two topics — a book whose last change is before the trade at the stop
    ///     does not price the exit; the first later book does.
    /// </summary>
    [Test]
    public async Task A_book_that_does_not_show_the_trade_yet_does_not_price_the_exit()
    {
        var bench = new CandidateBench();
        Idea idea = await bench.Born(Noon.AddSeconds(5));
        CandidateProcessor worker = await Enter(bench, "BTCUSDT");
        bench.Minutes("BTCUSDT", Noon, 5);
        bench.Live.Set("BTCUSDT", 97.95m, 97.97m, at: Noon.AddMinutes(2).AddSeconds(59));

        bench.Trade("BTCUSDT", 98.00m, Noon.AddMinutes(3));
        await bench.At(Noon.AddMinutes(3).AddSeconds(1), worker);
        CandidateAttempt waiting = await bench.Attempt(idea.Id);
        Assert.That((waiting.State, waiting.ExitReason, waiting.ExitPrice), Is.EqualTo((CandidateAttemptState.Open, ExitReason.Stop, (decimal?)null)), "the bids of 97.95 are from before the trade");

        bench.Live.Set("BTCUSDT", 97.50m, 97.52m, at: Noon.AddMinutes(3).AddSeconds(2));
        await bench.At(Noon.AddMinutes(3).AddSeconds(3), worker);
        CandidateAttempt closed = await bench.Attempt(idea.Id);
        Assert.That((closed.State, closed.ExitPrice, closed.ExitExchangeAt), Is.EqualTo((CandidateAttemptState.Closed, (decimal?)97.50m, (DateTimeOffset?)Noon.AddMinutes(3).AddSeconds(2))));
    }

    /// <summary>
    ///     Review finding 3: a needed pair whose book was closed for good, or has not been synced for <c>MaxUnsynced</c>, is
    ///     subscribed anew.
    /// </summary>
    [Test]
    public async Task A_book_closed_for_good_or_long_unsynced_is_subscribed_anew()
    {
        var bench = new CandidateBench(settings => settings.MaxUnsynced = TimeSpan.FromSeconds(30));
        Idea idea = await bench.Born(Noon.AddSeconds(5));
        CandidateProcessor worker = await Enter(bench, "BTCUSDT");
        int opened = bench.Live.Opened.Count;

        bench.Live.Unsync("BTCUSDT");
        await bench.At(Noon.AddMinutes(1), worker);
        await bench.At(Noon.AddMinutes(1).AddSeconds(29), worker);
        Assert.That(bench.Live.Opened, Has.Count.EqualTo(opened), "29 s is under the limit");
        await bench.At(Noon.AddMinutes(1).AddSeconds(30), worker);
        Assert.That((bench.Live.Opened.Count, bench.Live.Closed.Count, bench.Live.Open), Is.EqualTo((opened + 1, 1, new[] { "BTCUSDT" })));

        bench.Live.Break("BTCUSDT");
        await bench.At(Noon.AddMinutes(2), worker);
        Assert.That((bench.Live.Opened.Count, bench.Live.Closed.Count, bench.Live.Open), Is.EqualTo((opened + 2, 2, new[] { "BTCUSDT" })));
        Assert.That((await bench.Attempt(idea.Id)).State, Is.EqualTo(CandidateAttemptState.Open));
    }

    /// <summary>
    ///     Review finding 4: new pairs are subscribed a few a pass, the most needed first — an open position before a decision.
    /// </summary>
    [Test]
    public async Task New_pairs_are_subscribed_a_few_a_pass_and_an_open_position_first()
    {
        var bench = new CandidateBench();
        Idea btc = await bench.Born(Noon.AddSeconds(5));
        await (await Enter(bench, "BTCUSDT")).DisposeAsync();
        Idea eth = await bench.Born(Noon.AddSeconds(30), symbol: "ETHUSDT", moment: Noon.AddSeconds(25));
        bench.Live.Set("ETHUSDT", 100.00m, 100.02m);
        CandidateProcessor paced = bench.Worker(Pilot(settings => settings.MaxOpeningsPerPass = 1));

        await bench.At(Noon.AddSeconds(31), paced);
        Assert.That(bench.Live.Open, Is.EqualTo(new[] { "BTCUSDT" }), "the position first, one a pass");
        await bench.At(Noon.AddSeconds(32), paced);
        Assert.That(bench.Live.Open, Is.EqualTo(new[] { "BTCUSDT", "ETHUSDT" }));
        Assert.That(((await bench.Attempt(btc.Id)).State, (await bench.Event(eth.Id)).Decision), Is.EqualTo((CandidateAttemptState.Open, CandidateDecision.Admitted)));
    }

    /// <summary>
    ///     Review finding 5: a pass follows the open positions before it subscribes to new pairs — a pair slow to open does not
    ///     hold the exit of a position back.
    /// </summary>
    [Test]
    public async Task A_pair_slow_to_open_does_not_hold_the_exit_of_a_position_back()
    {
        var bench = new CandidateBench();
        Idea btc = await bench.Born(Noon.AddSeconds(5));
        CandidateProcessor worker = await Enter(bench, "BTCUSDT");
        bench.Minutes("BTCUSDT", Noon, 5);
        await bench.Born(Noon.AddMinutes(3), symbol: "ETHUSDT", moment: Noon.AddMinutes(3));
        var gate = new TaskCompletionSource();
        bench.Live.Gates["ETHUSDT"] = gate;
        bench.Live.Set("BTCUSDT", 103.10m, 103.12m, at: Noon.AddMinutes(3));
        bench.Trade("BTCUSDT", 103.00m, Noon.AddMinutes(3));

        bench.Time.SetUtcNow(Noon.AddMinutes(3).AddSeconds(1));
        Task pass = worker.PassAsync(CancellationToken.None);
        await ProfitFox.Tests.Integration.Worker.Poll.Until("the exit while ETHUSDT opens", async () => (await bench.Attempt(btc.Id)).State == CandidateAttemptState.Closed, TimeSpan.FromSeconds(3));
        Assert.That(pass.IsCompleted, Is.False, "the opening of ETHUSDT is still held");
        gate.SetResult();
        await pass;
        Assert.That(bench.Live.Open, Is.EqualTo(new[] { "BTCUSDT", "ETHUSDT" }));
    }

    /// <summary>
    ///     Spec «Просроченное решение после простоя»: an event decided after the limit of age is skipped without a book.
    /// </summary>
    [Test]
    public async Task An_event_decided_after_a_downtime_is_stale_and_needs_no_book()
    {
        var bench = new CandidateBench();
        Idea idea = await bench.Born(Noon.AddSeconds(5));
        bench.Live.Set("BTCUSDT", 100.00m, 100.02m);

        await bench.At(Noon.AddMinutes(3), bench.Worker());

        Assert.That(((await bench.Event(idea.Id)).Decision, (await bench.Event(idea.Id)).ReasonCode), Is.EqualTo((CandidateDecision.Skipped, "idea-stale")));
        Assert.That((bench.Live.Opened.Count, bench.Live.Reads, await Count("candidate_attempts")), Is.EqualTo((0, 0, 0)));
    }

    /// <summary>
    ///     Spec «Пилот отключён с активными позициями»: a Worker with the pilot off takes no new decision and opens no
    ///     subscription for it, but follows the open position by the trades of its pair to its end by its profile.
    /// </summary>
    [Test]
    public async Task A_pilot_switched_off_finishes_its_positions_and_admits_nothing_new()
    {
        var bench = new CandidateBench();
        Idea open = await bench.Born(Noon.AddSeconds(5));
        await (await Enter(bench, "BTCUSDT")).DisposeAsync();
        Idea fresh = await bench.Born(Noon.AddMinutes(5).AddSeconds(5), symbol: "ETHUSDT", moment: Noon.AddMinutes(5));
        bench.Live.Set("ETHUSDT", 100.00m, 100.02m);
        bench.Minutes("BTCUSDT", Noon, 12);
        bench.Live.Set("BTCUSDT", 103.10m, 103.12m, at: Noon.AddMinutes(10));
        CandidateProcessor off = bench.Worker(Pilot(settings => settings.Enabled = false));

        await bench.At(Noon.AddMinutes(5).AddSeconds(8), off);
        await bench.At(Noon.AddMinutes(9).AddSeconds(5), off);
        bench.Trade("BTCUSDT", 103.00m, Noon.AddMinutes(10));
        await bench.At(Noon.AddMinutes(11).AddSeconds(30), off);

        Assert.That(((await bench.Attempt(open.Id)).State, (await bench.Attempt(open.Id)).ExitReason), Is.EqualTo((CandidateAttemptState.Closed, ExitReason.Target)));
        Assert.That(((await bench.Event(fresh.Id)).Decision, (await bench.Event(fresh.Id)).ReasonCode), Is.EqualTo((CandidateDecision.Skipped, "pilot-off")));
        Assert.That(bench.Live.Opened.Select(opened => opened.Symbol), Has.No.Member("ETHUSDT"));
    }

    /// <summary>
    ///     Spec «Выключенный пилот»: a Worker with the default section asks nothing of the exchange, subscribes to nothing and
    ///     writes nothing.
    /// </summary>
    [Test]
    public async Task The_default_pilot_asks_nothing_and_writes_nothing()
    {
        var bench = new CandidateBench();
        CandidateProcessor worker = bench.Worker(new CandidateSettings());

        await bench.At(Noon.AddMinutes(1), worker);

        Assert.That((bench.Live.Opened.Count, bench.Bybit.Calls.Count, bench.Market.Reads), Is.EqualTo((0, 0, 0)));
        Assert.That((await Count("candidate_profiles"), await Count("candidate_events")), Is.EqualTo((0, 0)));
    }

    /// <summary>
    ///     The limit of requests of the exchange pauses the requests of the rules; the decision waits while the idea is fresh.
    /// </summary>
    [Test]
    public async Task A_refusal_for_the_limit_of_requests_puts_the_decision_off_while_the_idea_is_fresh()
    {
        var bench = new CandidateBench(settings => settings.LimitPause = TimeSpan.FromSeconds(10));
        Idea idea = await bench.Born(Noon.AddSeconds(5));
        bench.Live.Set("BTCUSDT", 100.00m, 100.02m);
        bench.Bybit.RulesUnavailable = true;
        CandidateProcessor worker = bench.Worker();

        await bench.At(Noon.AddSeconds(8), worker);
        Assert.That((await bench.Event(idea.Id)).Decision, Is.EqualTo(CandidateDecision.Pending));
        await bench.At(Noon.AddSeconds(12), worker);
        Assert.That(bench.Bybit.Calls, Has.Count.EqualTo(1), "paused for 10 s");

        bench.Bybit.RulesUnavailable = false;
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
        bench.Live.Set("BTCUSDT", 100.00m, 100.02m);
        CandidateProcessor worker = bench.Worker();
        await bench.At(Noon.AddSeconds(8), worker);
        idea.State = ProfitFox.Domain.Entities.Ideas.Enums.IdeaState.Closed;
        await bench.Ideas.SaveAsync(idea, CancellationToken.None);

        await bench.At(Noon.AddSeconds(11), worker);

        CandidateAttempt attempt = await bench.Attempt(idea.Id);
        Assert.That((attempt.State, attempt.ReasonCode, attempt.EntryPrice), Is.EqualTo((CandidateAttemptState.Unfilled, "idea-closed", (decimal?)null)));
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
        bench.Live.Set("BTCUSDT", 100.00m, 100.02m);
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
    ///     Review finding 5: a pair that settles every hour needs its payment of 13:00 for a position from 12:00 to 13:29;
    ///     without it the result is short of data, as with eight hours.
    /// </summary>
    [Test]
    public async Task A_pair_of_an_hourly_funding_needs_its_hourly_payment()
    {
        var bench = new CandidateBench();
        bench.Bybit.Pair("BTCUSDT", 100, step: 0.01m, minQuantity: 0.01m, minNotional: 5m, funding: TimeSpan.FromHours(1));
        Idea idea = await bench.Born(Noon.AddSeconds(5));
        CandidateProcessor worker = await Enter(bench, "BTCUSDT");
        Assert.That((await bench.Attempt(idea.Id)).FundingInterval, Is.EqualTo(TimeSpan.FromHours(1)));
        bench.Minutes("BTCUSDT", Noon, 95);
        bench.Live.Set("BTCUSDT", 103.10m, 103.12m, at: Noon.AddMinutes(89).AddSeconds(30));
        bench.Trade("BTCUSDT", 103.00m, Noon.AddMinutes(89).AddSeconds(30));

        await bench.At(Noon.AddMinutes(90).AddSeconds(20), worker);
        CandidateAttempt waiting = await bench.Attempt(idea.Id);
        Assert.That((waiting.State, waiting.ExitReason, waiting.ExitPrice, waiting.CheckedUntil), Is.EqualTo((CandidateAttemptState.Open, ExitReason.Target, (decimal?)103.10m, (DateTimeOffset?)Noon.AddMinutes(89))), "the payment of 13:00 may still come");

        await bench.At(Noon.AddMinutes(100).AddSeconds(30), worker);
        Assert.That(((await bench.Attempt(idea.Id)).State, (await bench.Attempt(idea.Id)).ReasonCode), Is.EqualTo((CandidateAttemptState.Insufficient, "funding-gap")));
    }

    // The ideas of the pairs, born at 12:00:05, decided at 12:00:08 by the book 100.00 / 100.02 and entered at 12:00:11 by
    // the book 100.01 / 100.03 — a long at 100.03, a short at 100.01 —; the Worker that holds their subscriptions.
    private static async Task<CandidateProcessor> Enter(CandidateBench bench, params string[] symbols)
    {
        foreach (string symbol in symbols)
        {
            bench.Live.Set(symbol, 100.00m, 100.02m);
        }

        CandidateProcessor worker = bench.Worker();
        await bench.At(Noon.AddSeconds(8), worker);
        foreach (string symbol in symbols)
        {
            bench.Live.Set(symbol, 100.01m, 100.03m);
        }

        await bench.At(Noon.AddSeconds(11), worker);
        foreach (CandidateAttempt attempt in await bench.Candidates.AttemptsAsync([CandidateAttemptState.Open], CancellationToken.None))
        {
            Assert.That(attempt.EntryReceivedAt, Is.EqualTo(Noon.AddSeconds(11)));
        }

        Assert.That(await bench.Candidates.AttemptsAsync([CandidateAttemptState.Open], CancellationToken.None), Has.Count.EqualTo(symbols.Length));
        return worker;
    }
}
