using Dapper;

using Npgsql;

using ProfitFox.Application.Services.Candidates;
using ProfitFox.Domain.Entities.Candidates;
using ProfitFox.Domain.Entities.Candidates.Enums;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Lists;
using ProfitFox.Tests.Integration.Application.Services.Candidates;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Ideas;

namespace ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.Dapper.Repositories.Candidates;

/// <summary>
///     Change add-idea-candidate-shadow, tasks 1.2, 1.3, 2.3, 2.4 and 4.1: the journal of candidates on PostgreSQL — the event
///     written once with the first insert of an idea, the profile kept by its version, the last place of a day taken once,
///     a group decided once by two writers, a transition written once, and the list and the summary with their denominators.
/// </summary>
[NonParallelizable]
public sealed class CandidateRepositoryTests
{
    private static readonly DateTimeOffset Noon = CandidateBench.Noon;

    private ICandidateRepository _candidates = null!;
    private IIdeaRepository _ideas = null!;

    [SetUp]
    public async Task Empty()
    {
        await BenchDatabase.Reset();
        _candidates = BenchServices.Get<ICandidateRepository>();
        _ideas = BenchServices.Get<IIdeaRepository>();
    }

    [Test]
    public async Task The_event_is_written_once_with_the_first_insert_and_the_score_it_wrote()
    {
        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync("INSERT INTO label_weights (text, long_weight, short_weight) VALUES ('⚡ всплеск', 1.25, -0.5)");
        }

        CandidatePilot pilot = await Pilot();
        Idea idea = IdeaGenerator.Generate(strategy: CandidateBench.Strategy, symbol: "BTCUSDT", side: EntrySide.Long, moment: Noon, labels: ["⚡ всплеск"]);
        CandidateIntake intake = pilot.Intake(idea, live: true, Noon.AddSeconds(3))!;

        Assert.That(await _ideas.AddAsync(idea, CancellationToken.None, intake), Is.True);
        Assert.That(await _ideas.AddAsync(idea, CancellationToken.None, intake with { AvailableAt = Noon.AddSeconds(9) }), Is.False);

        CandidateEvent written = (await _candidates.GroupEventsAsync("BTCUSDT", Noon, CancellationToken.None)).Single();
        Assert.That((written.IdeaId, written.Score, written.AvailableAt, written.Priority, written.ProfileVersion, written.Timeframe, written.Decision),
            Is.EqualTo((idea.Id, 1.25m, Noon.AddSeconds(3), 0, "pilot-1", "4h", CandidateDecision.Pending)));
    }

    [Test]
    public async Task No_event_without_an_intake_or_with_a_profile_of_another_content()
    {
        CandidatePilot pilot = await Pilot();
        Idea plain = IdeaGenerator.Generate(strategy: CandidateBench.Strategy, side: EntrySide.Long, moment: Noon);
        Idea forged = IdeaGenerator.Generate(strategy: CandidateBench.Strategy, symbol: "ETHUSDT", side: EntrySide.Long, moment: Noon);

        await _ideas.AddAsync(plain, CancellationToken.None);
        await _ideas.AddAsync(forged, CancellationToken.None, pilot.Intake(forged, true, Noon.AddSeconds(3))! with { Fingerprint = "other" });

        Assert.That(await CandidateBench.Count("candidate_events"), Is.EqualTo(0));
        Assert.That(await CandidateBench.Count("ideas"), Is.EqualTo(2), "the ideas are written as before");
    }

    [Test]
    public async Task One_version_of_the_profile_is_one_content_for_good()
    {
        CandidateSettings settings = CandidateBench.Pilot();
        var first = new CandidatePilot(settings);
        Assert.That(await first.RegisterAsync(_candidates, null, CancellationToken.None), Is.True);
        Assert.That(await new CandidatePilot(CandidateBench.Pilot()).RegisterAsync(_candidates, null, CancellationToken.None), Is.True, "the same content again");

        var changed = new CandidatePilot(CandidateBench.Pilot(changed => changed.MaxSpreadBps = 25));
        Assert.That(await changed.RegisterAsync(_candidates, null, CancellationToken.None), Is.False);
        Assert.That(changed.Enabled, Is.False);
        Assert.That(CandidateProfileJson.Deserialize((await _candidates.ProfileAsync("pilot-1", CancellationToken.None))!).MaxSpreadBps, Is.EqualTo(10m));
    }

    /// <summary>
    ///     Spec «Достигнут суточный лимит»: two transactions for the last place, many times over, give it to exactly one.
    /// </summary>
    [Test]
    public async Task Two_admissions_for_the_last_place_of_a_day_get_exactly_one([Range(1, 10)] int round)
    {
        await Pilot();
        var day = new DateOnly(2026, 12, 2);
        await _candidates.DecideAsync(await Admission("SOLUSDT", Noon.AddHours(-4)), CancellationToken.None);

        CandidateDecisionResult[] results = await Task.WhenAll(
            Task.Run(async () => await _candidates.DecideAsync(await Admission("BTCUSDT", Noon, limit: 2), CancellationToken.None)),
            Task.Run(async () => await _candidates.DecideAsync(await Admission("ETHUSDT", Noon, limit: 2), CancellationToken.None)));

        Assert.That(results, Is.EquivalentTo(new[] { CandidateDecisionResult.Written, CandidateDecisionResult.DailyLimit }));
        Assert.That((await _candidates.UsedAsync(day, CancellationToken.None), await CandidateBench.Count("candidate_attempts")), Is.EqualTo((2, 2)));
    }

    /// <summary>
    ///     Spec «Повтор после смены Worker»: the same decision written by two Workers at once is one group, one attempt and one
    ///     place; the second learns the group is decided.
    /// </summary>
    [Test]
    public async Task One_group_decided_by_two_writers_at_once_is_written_once()
    {
        await Pilot();
        CandidateGroupDecision first = await Admission("BTCUSDT", Noon);
        CandidateAttempt a = first.Attempt!;
        var groupId = Guid.NewGuid();
        CandidateGroupDecision second = first with
        {
            GroupId = groupId,
            Attempt = new CandidateAttempt
            {
                Id = Guid.NewGuid(), GroupId = groupId, IdeaId = a.IdeaId, ProfileVersion = a.ProfileVersion, Symbol = a.Symbol, Side = a.Side, UtcDay = a.UtcDay,
                Quantity = a.Quantity, ReferencePrice = a.ReferencePrice, StopPrice = a.StopPrice, TargetPrice = a.TargetPrice, Until = a.Until,
                DecidedAt = a.DecidedAt, DueAt = a.DueAt, Deadline = a.Deadline
            }
        };

        CandidateDecisionResult[] results = await Task.WhenAll(
            Task.Run(() => _candidates.DecideAsync(first, CancellationToken.None)),
            Task.Run(() => _candidates.DecideAsync(second, CancellationToken.None)));

        Assert.That(results, Is.EquivalentTo(new[] { CandidateDecisionResult.Written, CandidateDecisionResult.AlreadyDecided }));
        Assert.That((await CandidateBench.Count("candidate_groups"), await CandidateBench.Count("candidate_attempts"), await _candidates.UsedAsync(new DateOnly(2026, 12, 2), CancellationToken.None)), Is.EqualTo((1, 1, 1)));
        Assert.That((await _candidates.GroupEventsAsync("BTCUSDT", Noon, CancellationToken.None)).Single().Decision, Is.EqualTo(CandidateDecision.Admitted));
    }

    [Test]
    public async Task A_transition_holds_once_and_an_ended_attempt_never_changes()
    {
        await Pilot();
        CandidateGroupDecision decision = await Admission("BTCUSDT", Noon);
        await _candidates.DecideAsync(decision, CancellationToken.None);
        CandidateAttempt mine = (await _candidates.FindAttemptAsync(decision.Attempt!.Id, CancellationToken.None))!;
        CandidateAttempt theirs = (await _candidates.FindAttemptAsync(decision.Attempt!.Id, CancellationToken.None))!;

        mine.State = CandidateAttemptState.Unfilled;
        mine.ReasonCode = "adverse";
        theirs.State = CandidateAttemptState.Open;
        theirs.EntryPrice = 100;

        Assert.That(await _candidates.SaveAttemptAsync(mine, CancellationToken.None), Is.True);
        Assert.That(await _candidates.SaveAttemptAsync(theirs, CancellationToken.None), Is.False);
        Assert.That(await _candidates.SaveAttemptAsync(mine, CancellationToken.None), Is.False, "an unfilled attempt is ended");
        CandidateAttempt read = (await _candidates.FindAttemptAsync(decision.Attempt!.Id, CancellationToken.None))!;
        Assert.That((read.State, read.EntryPrice, read.Revision, await _candidates.ActiveAsync("BTCUSDT", CancellationToken.None)), Is.EqualTo((CandidateAttemptState.Unfilled, (decimal?)null, 1, (CandidateAttempt?)null)));
        Assert.That(await _candidates.UsedAsync(new DateOnly(2026, 12, 2), CancellationToken.None), Is.EqualTo(1), "the place stays taken");
    }

    /// <summary>
    ///     Change use-live-book-in-candidate-pilot, task 4.1 (spec «Решение объяснимо оператору»): the books of the decision, the
    ///     entry and the exit, the trade of the trigger and the moment the trades were seen up to are kept with the attempt
    ///     level for level.
    /// </summary>
    [Test]
    public async Task The_books_of_the_moments_and_the_trigger_trade_are_kept_with_the_attempt()
    {
        await Pilot();
        CandidateGroupDecision admitted = await Admission("BTCUSDT", Noon);
        OrderBookSnapshot decision = Book(100.00m, 100.02m, Noon.AddSeconds(4.5), Noon.AddSeconds(5));
        await _candidates.DecideAsync(admitted with { Attempt = Copy(admitted.Attempt!, decision) }, CancellationToken.None);
        CandidateAttempt attempt = (await _candidates.FindAttemptAsync(admitted.Attempt!.Id, CancellationToken.None))!;
        OrderBookSnapshot entry = Book(100.01m, 100.03m, Noon.AddSeconds(6.9), Noon.AddSeconds(7.123));
        OrderBookSnapshot exit = Book(103.10m, 103.12m, Noon.AddMinutes(11).AddSeconds(2), Noon.AddMinutes(11).AddSeconds(2.004));
        attempt.State = CandidateAttemptState.Open;
        attempt.EntryBook = entry;
        attempt.WatchedUntil = Noon.AddMinutes(11);
        attempt.TriggerAt = Noon.AddMinutes(11).AddSeconds(2);
        attempt.TriggerPrice = 103.0001m;
        attempt.ExitBook = exit;
        Assert.That(await _candidates.SaveAttemptAsync(attempt, CancellationToken.None), Is.True);

        CandidateAttempt read = (await _candidates.FindAttemptAsync(attempt.Id, CancellationToken.None))!;

        Assert.That((read.DecisionBook, read.EntryBook, read.ExitBook), Is.EqualTo((decision, entry, exit)));
        Assert.That((read.TriggerAt, read.TriggerPrice, read.WatchedUntil), Is.EqualTo(((DateTimeOffset?)Noon.AddMinutes(11).AddSeconds(2), (decimal?)103.0001m, (DateTimeOffset?)Noon.AddMinutes(11))));
        Assert.That(read.EntryBook!.Bids, Has.Count.EqualTo(25));
    }

    private static OrderBookSnapshot Book(decimal bid, decimal ask, DateTimeOffset exchangeAt, DateTimeOffset receivedAt)
    {
        return new OrderBookSnapshot(
            "BTCUSDT",
            [.. Enumerable.Range(0, 25).Select(index => new BookLevel(bid - index * 0.01m, 1.5m + index))],
            [.. Enumerable.Range(0, 25).Select(index => new BookLevel(ask + index * 0.01m, 0.25m * (index + 1)))],
            exchangeAt,
            receivedAt);
    }

    private static CandidateAttempt Copy(CandidateAttempt attempt, OrderBookSnapshot book)
    {
        return new CandidateAttempt
        {
            Id = attempt.Id, GroupId = attempt.GroupId, IdeaId = attempt.IdeaId, ProfileVersion = attempt.ProfileVersion, Symbol = attempt.Symbol, Side = attempt.Side,
            UtcDay = attempt.UtcDay, Quantity = attempt.Quantity, ReferencePrice = attempt.ReferencePrice, StopPrice = attempt.StopPrice, TargetPrice = attempt.TargetPrice,
            Until = attempt.Until, DecidedAt = attempt.DecidedAt, DueAt = attempt.DueAt, Deadline = attempt.Deadline, DecisionBook = book, DecisionBookAt = book.ExchangeAt
        };
    }

    /// <summary>
    ///     Spec «Сводка с явными знаменателями»: a position short of data counts apart and gives no zero to the mean.
    /// </summary>
    [Test]
    public async Task The_summary_counts_a_position_short_of_data_apart_from_the_results()
    {
        await Pilot();
        CandidateGroupDecision won = await Admission("BTCUSDT", Noon);
        CandidateGroupDecision unknown = await Admission("ETHUSDT", Noon);
        await _candidates.DecideAsync(won, CancellationToken.None);
        await _candidates.DecideAsync(unknown, CancellationToken.None);
        await End(won.Attempt!.Id, CandidateAttemptState.Closed, net: 2m);
        await End(unknown.Attempt!.Id, CandidateAttemptState.Insufficient, net: null);

        CandidateSummary summary = await _candidates.SummaryAsync(new CandidateListQuery { Version = "pilot-1" }, CancellationToken.None);
        ListPage<CandidateRow> insufficient = await _candidates.ListAsync(new CandidateListQuery { State = CandidateRowState.Insufficient }, CancellationToken.None);

        CandidateFunnel funnel = summary.Funnel;
        Assert.That((funnel.Ideas, funnel.Groups, funnel.Admitted, funnel.Filled, funnel.Closed, funnel.Insufficient), Is.EqualTo((2, 2, 2, 2, 1, 1)));
        Assert.That((funnel.SumNet, funnel.MeanNet, funnel.MeanNetR, funnel.SumNetAfterReserve), Is.EqualTo(((decimal?)2m, (decimal?)2m, (decimal?)1m, (decimal?)1.95m)));
        Assert.That(summary.Versions.Single().Version, Is.EqualTo("pilot-1"));
        Assert.That(summary.Rows.Single().Funnel.Ideas, Is.EqualTo(2));
        Assert.That(summary.Reasons.Single(), Is.EqualTo(new CandidateReasonCount("funding-gap", 1)));
        Assert.That(insufficient.Items.Select(row => (row.Event.Symbol, row.Attempt!.Net, row.StrategyName)), Is.EqualTo(new[] { ("ETHUSDT", (decimal?)null, "funding-short") }));
        Assert.That((await _candidates.SummaryAsync(new CandidateListQuery { Version = "other" }, CancellationToken.None)).Funnel.MeanNet, Is.Null, "no closed position, no mean");
    }

    /// <summary>
    ///     The summary of results kept with the 28 digits of a .NET decimal, as the pilot computes them, failed in production
    ///     (v41): the average PostgreSQL gave had more digits than a decimal holds. It is rounded to ten places now.
    /// </summary>
    [Test]
    public async Task The_summary_reads_the_averages_of_results_with_every_digit_of_a_decimal()
    {
        await Pilot();
        decimal[] bps = [-78.297070080902991459405925000m, -70.902925076975709887102292000m, -115.80963935116283000000000001m];
        decimal[] r = [-1.4453974884636384823404100552m, -1.2208978405402022622559778856m, -1.4030628469041493000000000001m];
        string[] symbols = ["BTCUSDT", "ETHUSDT", "SOLUSDT"];
        for (int index = 0; index < bps.Length; index++)
        {
            CandidateGroupDecision decision = await Admission(symbols[index], Noon);
            await _candidates.DecideAsync(decision, CancellationToken.None);
            CandidateAttempt attempt = (await _candidates.FindAttemptAsync(decision.Attempt!.Id, CancellationToken.None))!;
            attempt.State = CandidateAttemptState.Closed;
            attempt.EntryPrice = 0.0282300847457627118644067797m;
            attempt.EntryReceivedAt = Noon.AddSeconds(10);
            attempt.Net = bps[index] / 100;
            attempt.NetBps = bps[index];
            attempt.NetR = r[index];
            attempt.Reserve = 0.0499672522m;
            attempt.ReasonCode = "closed";
            Assert.That(await _candidates.SaveAttemptAsync(attempt, CancellationToken.None), Is.True);
        }

        CandidateSummary summary = await _candidates.SummaryAsync(new CandidateListQuery(), CancellationToken.None);

        Assert.That(summary.Funnel.Closed, Is.EqualTo(3));
        Assert.That(summary.Funnel.MeanNetBps, Is.EqualTo(Math.Round(bps.Average(), 10)));
        Assert.That(summary.Funnel.MeanNetR, Is.EqualTo(Math.Round(r.Average(), 10)));
        Assert.That(summary.Rows.Single().Funnel.MeanNetBps, Is.EqualTo(Math.Round(bps.Average(), 10)));
    }

    private async Task End(Guid id, CandidateAttemptState state, decimal? net)
    {
        CandidateAttempt attempt = (await _candidates.FindAttemptAsync(id, CancellationToken.None))!;
        attempt.State = state;
        attempt.EntryPrice = 100;
        attempt.EntryReceivedAt = Noon.AddSeconds(10);
        attempt.Net = net;
        attempt.NetR = net / 2;
        attempt.Reserve = net is null ? null : 0.05m;
        attempt.ReasonCode = state == CandidateAttemptState.Closed ? "closed" : "funding-gap";
        Assert.That(await _candidates.SaveAttemptAsync(attempt, CancellationToken.None), Is.True);
    }

    private async Task<CandidatePilot> Pilot()
    {
        var pilot = new CandidatePilot(CandidateBench.Pilot());
        await pilot.RegisterAsync(_candidates, null, CancellationToken.None);
        return pilot;
    }

    // The admission of a fresh long idea of the pair, its event written first.
    private async Task<CandidateGroupDecision> Admission(string symbol, DateTimeOffset moment, int limit = 5)
    {
        CandidatePilot pilot = await Pilot();
        Idea idea = IdeaGenerator.Generate(strategy: CandidateBench.Strategy, symbol: symbol, side: EntrySide.Long, moment: moment, close: 100);
        await _ideas.AddAsync(idea, CancellationToken.None, pilot.Intake(idea, true, moment.AddSeconds(3)) ?? new CandidateIntake("pilot-1", pilot.Fingerprint!, moment.AddSeconds(3), 0));
        var groupId = Guid.NewGuid();
        var attempt = new CandidateAttempt
        {
            Id = Guid.NewGuid(), GroupId = groupId, IdeaId = idea.Id, ProfileVersion = "pilot-1", Symbol = symbol, Side = EntrySide.Long,
            UtcDay = DateOnly.FromDateTime(moment.UtcDateTime), Quantity = 1, ReferencePrice = 100, StopPrice = 98, TargetPrice = 103,
            Until = moment.AddHours(4), DecidedAt = moment.AddSeconds(5), DueAt = moment.AddSeconds(7), Deadline = moment.AddSeconds(37)
        };
        return new CandidateGroupDecision(groupId, symbol, moment, "pilot-1", moment.AddSeconds(3), moment.AddSeconds(5), CandidateReasons.Admitted, idea.Id,
            [new CandidateEventDecision(idea.Id, CandidateDecision.Admitted, CandidateReasons.Admitted, idea.Id)], attempt, limit);
    }
}
