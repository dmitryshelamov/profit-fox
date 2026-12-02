using System.Collections.Concurrent;

using Microsoft.Extensions.Logging;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Domain.Entities.Candidates;
using ProfitFox.Domain.Entities.Candidates.Enums;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Ideas.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Candidates;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Execution;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Application.Services.Candidates;

/// <summary>
///     The processor of the pilot (change add-idea-candidate-shadow, design.md, decisions 2–4): a pass first follows the open
///     virtual positions — they come first for the requests —, then enters the attempts whose delay is over, then decides the
///     groups whose window of collection ended. The requests go outside the transactions, at most
///     <see cref="CandidateSettings.Parallelism" /> at once, each within <see cref="CandidateSettings.RequestTimeout" />, under
///     one budget a minute; a refusal for the limit pauses them. Every write is a transition that holds once, so a pass
///     repeated by another Worker after a failure writes nothing twice. Only public data: no key, no account, no order.
/// </summary>
public sealed class CandidateProcessor
{
    private static readonly TimeSpan OneMinute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CatalogAge = TimeSpan.FromHours(1);
    private static readonly TimeSpan RulesAge = TimeSpan.FromHours(1);

    private readonly ICandidateRepository _candidates;
    private readonly IIdeaRepository _ideas;
    private readonly IOrderBookSource _books;
    private readonly IExchangeMarket _market;
    private readonly IRecentHistory _history;
    private readonly IInstrumentCatalog _catalog;
    private readonly CandidatePilot _pilot;
    private readonly TimeProvider _time;
    private readonly ILogger? _logger;
    private readonly ConcurrentDictionary<string, CandidateProfile> _profiles = new ConcurrentDictionary<string, CandidateProfile>(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (PairRules? Rules, DateTimeOffset At)> _rules = new ConcurrentDictionary<string, (PairRules? Rules, DateTimeOffset At)>(StringComparer.Ordinal);
    private Dictionary<string, string> _instruments = new Dictionary<string, string>(StringComparer.Ordinal);
    private DateTimeOffset _instrumentsAt = DateTimeOffset.MinValue;

    public CandidateProcessor(
        ICandidateRepository candidates,
        IIdeaRepository ideas,
        IOrderBookSource books,
        IExchangeMarket market,
        IRecentHistory history,
        IInstrumentCatalog catalog,
        CandidatePilot pilot,
        TimeProvider time,
        ILogger? logger = null,
        RequestBudget? budget = null)
    {
        _candidates = candidates;
        _ideas = ideas;
        _books = books;
        _market = market;
        _history = history;
        _catalog = catalog;
        _pilot = pilot;
        _time = time;
        _logger = logger;
        Budget = budget ?? new RequestBudget(pilot.Settings.RequestsPerMinute, time);
    }

    /// <summary>
    ///     The budget of the public requests: what was taken from it is the number of requests to the exchange.
    /// </summary>
    public RequestBudget Budget { get; }

    private CandidateSettings Settings => _pilot.Settings;

    /// <summary>
    ///     One pass; true when work is left — an event with no decision or an active attempt.
    /// </summary>
    public async Task<bool> PassAsync(CancellationToken cancellationToken)
    {
        if (_pilot.Profile is not null && !_pilot.Registered)
        {
            await _pilot.RegisterAsync(_candidates, _logger, cancellationToken);
        }

        await ForEach(await _candidates.AttemptsAsync([CandidateAttemptState.Open], cancellationToken), FollowAsync, cancellationToken);
        DateTimeOffset now = _time.GetUtcNow();
        await ForEach(
            [.. (await _candidates.AttemptsAsync([CandidateAttemptState.Waiting], cancellationToken)).Where(attempt => attempt.DueAt <= now)],
            EnterAsync,
            cancellationToken);
        IReadOnlyList<CandidateEvent> pending = await _candidates.PendingAsync(Settings.BatchSize, cancellationToken);
        await ForEach([.. pending.GroupBy(item => (item.Symbol, item.Moment)).Select(group => group.Key)], DecideAsync, cancellationToken);
        return await _candidates.AnyWorkAsync(cancellationToken);
    }

    private async Task ForEach<T>(IReadOnlyList<T> items, Func<T, CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        await Parallel.ForEachAsync(
            items,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Settings.Parallelism), CancellationToken = cancellationToken },
            async (item, token) =>
            {
                try
                {
                    await work(item, token);
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    _logger?.LogWarning(exception, "A step of the pilot of candidates failed and is repeated on the next pass.");
                }
            });
    }

    // ---- Decisions -------------------------------------------------------------------------------------------------------

    // The group of a pair and a candle once its window ended (design.md, decision 2): the events available by its end are
    // decided together; those that came later, and those of a group decided already, are late and change nothing.
    private async Task DecideAsync((string Symbol, DateTimeOffset Moment) key, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        if (await _candidates.GroupDecisionAsync(key.Symbol, key.Moment, cancellationToken) is { } decided)
        {
            await LateAsync(key, decided, now, cancellationToken);
            return;
        }

        IReadOnlyList<CandidateEvent> all = await _candidates.GroupEventsAsync(key.Symbol, key.Moment, cancellationToken);
        List<CandidateEvent> waiting = [.. all.Where(item => item.Decision == CandidateDecision.Pending)];
        if (waiting.Count == 0)
        {
            return;
        }

        DateTimeOffset first = all.Min(item => item.AvailableAt);
        CandidateEvent earliest = all.OrderBy(item => item.AvailableAt).ThenBy(item => item.IdeaId).First();
        CandidateProfile profile = await ProfileAsync(earliest.ProfileVersion, cancellationToken);
        DateTimeOffset windowEnd = first + profile.GroupWindow;
        if (now < windowEnd)
        {
            return;
        }

        // A Worker with the pilot off — off in its settings, or with a version kept under another content — leaves a fresh
        // group to a Worker with it on, who takes the lease over; only a group no Worker could admit any more, older than the
        // limit of its profile, it writes as «Пилот выключен», so the queue does not grow while the pilot is off everywhere.
        if (!_pilot.Enabled && waiting.Any(item => now - item.Moment <= profile.MaxIdeaAge))
        {
            return;
        }

        List<CandidateEvent> members = [.. waiting.Where(item => item.AvailableAt <= windowEnd)];
        var groupId = Guid.NewGuid();
        CandidateGroupDecision? decision = members.Count == 0
            ? Decision(key, groupId, first, now, profile, waiting, CandidateReasons.Late, null, null)
            : await DecisionAsync(key, groupId, first, members, cancellationToken);
        if (decision is null)
        {
            // The book or the budget may allow the admission on a later pass while the idea is fresh.
            return;
        }

        CandidateDecisionResult result = await _candidates.DecideAsync(decision, cancellationToken);
        if (result is CandidateDecisionResult.DailyLimit or CandidateDecisionResult.PairBusy)
        {
            CandidateReason reason = result == CandidateDecisionResult.DailyLimit ? CandidateReasons.DailyLimit : CandidateReasons.PairBusy;
            CandidateEvent representative = members.First(item => item.IdeaId == decision.RepresentativeId);
            await _candidates.DecideAsync(Decision(key, groupId, first, now, await ProfileAsync(representative.ProfileVersion, cancellationToken), members, reason, representative, null), cancellationToken);
        }

        if (members.Count < waiting.Count && await _candidates.GroupDecisionAsync(key.Symbol, key.Moment, cancellationToken) is { } written)
        {
            await LateAsync(key, written, now, cancellationToken);
        }
    }

    private async Task LateAsync((string Symbol, DateTimeOffset Moment) key, (Guid? Representative, Guid? Attempt) decided, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (CandidateEvent late in (await _candidates.GroupEventsAsync(key.Symbol, key.Moment, cancellationToken)).Where(item => item.Decision == CandidateDecision.Pending))
        {
            await _candidates.LateAsync(late.IdeaId, CandidateReasons.Late, decided.Representative, decided.Attempt, now, cancellationToken);
        }
    }

    private async Task<CandidateGroupDecision?> DecisionAsync((string Symbol, DateTimeOffset Moment) key, Guid groupId, DateTimeOffset first, List<CandidateEvent> members, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        CandidateEvent representative = CandidateRules.Representative(members);
        CandidateProfile profile = await ProfileAsync(representative.ProfileVersion, cancellationToken);
        if (!_pilot.Enabled)
        {
            return Decision(key, groupId, first, now, profile, members, CandidateReasons.PilotOff, null, null);
        }

        if (members.Select(item => item.Side).Distinct().Count() > 1)
        {
            return Decision(key, groupId, first, now, profile, members, CandidateReasons.Conflict, null, null);
        }

        (CandidateReason? reason, CandidateAttempt? attempt) = await AdmissionAsync(representative, groupId, profile, cancellationToken);
        if (reason is null)
        {
            return null;
        }

        return Decision(key, groupId, first, _time.GetUtcNow(), profile, members, reason, representative, attempt);
    }

    // The decision of a group: the representative gets the reason, the others are its duplicates; without a representative
    // every event gets the reason.
    private static CandidateGroupDecision Decision(
        (string Symbol, DateTimeOffset Moment) key,
        Guid groupId,
        DateTimeOffset first,
        DateTimeOffset now,
        CandidateProfile profile,
        IReadOnlyList<CandidateEvent> members,
        CandidateReason reason,
        CandidateEvent? representative,
        CandidateAttempt? attempt)
    {
        CandidateDecision kind = reason == CandidateReasons.Admitted ? CandidateDecision.Admitted
            : reason == CandidateReasons.Conflict ? CandidateDecision.Conflict
            : reason == CandidateReasons.Late ? CandidateDecision.Late
            : CandidateDecision.Skipped;
        List<CandidateEventDecision> events = [.. members.Select(item => representative is null || item.IdeaId == representative.IdeaId
            ? new CandidateEventDecision(item.IdeaId, kind, reason, representative?.IdeaId)
            : new CandidateEventDecision(item.IdeaId, CandidateDecision.Duplicate, CandidateReasons.Duplicate, representative.IdeaId))];
        return new CandidateGroupDecision(groupId, key.Symbol, key.Moment, representative?.ProfileVersion ?? profile.Version, first, now, reason, representative?.IdeaId, events, attempt, profile.MaxAttemptsPerUtcDay);
    }

    // The checks of the admission (design.md, decision 3): the idea is open, fresh and has time left, both its levels, the
    // pair holds no attempt, the day has a place, the pair trades, and a fresh book allows the quantity of the notional with
    // the limits of the profile. A book that may pass later is asked again on the next pass while the idea is fresh.
    private async Task<(CandidateReason? Reason, CandidateAttempt? Attempt)> AdmissionAsync(CandidateEvent representative, Guid groupId, CandidateProfile profile, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        Idea? idea = await _ideas.FindAsync(representative.IdeaId, cancellationToken);
        if (idea is null)
        {
            return (CandidateReasons.IdeaGone, null);
        }

        if (idea.State != IdeaState.Open)
        {
            return (CandidateReasons.IdeaClosed, null);
        }

        if (now - idea.Moment > profile.MaxIdeaAge)
        {
            return (CandidateReasons.IdeaStale, null);
        }

        if (idea.Exchange != Exchange.Bybit || idea.Until is not { } until)
        {
            return (CandidateReasons.IdeaGone, null);
        }

        if (until - now < profile.MinTimeLeft)
        {
            return (CandidateReasons.TimeShort, null);
        }

        (_, decimal? stop, decimal? target) = EntryCalculator.Levels(idea);
        if (stop is not { } stopPrice || target is not { } targetPrice)
        {
            return (CandidateReasons.NoLevels, null);
        }

        if (await _candidates.ActiveAsync(idea.Symbol, cancellationToken) is not null)
        {
            return (CandidateReasons.PairBusy, null);
        }

        var day = DateOnly.FromDateTime(now.UtcDateTime);
        if (await _candidates.UsedAsync(day, cancellationToken) >= profile.MaxAttemptsPerUtcDay)
        {
            return (CandidateReasons.DailyLimit, null);
        }

        // A step that may pass on a later pass waits while the idea stays fresh until then, and is the reason after.
        bool later = _time.GetUtcNow() + Settings.PollInterval + Settings.RequestTimeout < idea.Moment + profile.MaxIdeaAge;
        (PairRules? rules, bool known) = await RulesAsync(idea.Symbol, cancellationToken);
        if (!known)
        {
            return (later ? null : CandidateReasons.Budget, null);
        }

        if (rules is not { Trading: true })
        {
            return (CandidateReasons.Rules, null);
        }

        (OrderBookSnapshot? book, bool asked) = await BookAsync(idea.Symbol, profile.BookDepth, cancellationToken);
        if (!asked)
        {
            return (later ? null : CandidateReasons.Budget, null);
        }

        decimal basis = book is not null && CandidateRules.BookProblem(book, profile.MaxBookAge) is null
            ? CandidateRules.Taken(book, idea.Side)[0].Price
            : idea.CandleClose;
        if (CandidateRules.Quantity(rules, profile.NotionalUsdt, basis) is not { } quantity)
        {
            return (CandidateReasons.Minimum, null);
        }

        CandidateCheck check = CandidateRules.Check(profile, book, idea.Side, quantity, idea.CandleClose, stopPrice, targetPrice);
        if (!check.Passed)
        {
            return (check.Transient && later ? null : check.Reason!, null);
        }

        DateTimeOffset decided = _time.GetUtcNow();
        DateTimeOffset due = decided + profile.EntryDelay;
        return (CandidateReasons.Admitted, new CandidateAttempt
        {
            Id = Guid.NewGuid(),
            GroupId = groupId,
            IdeaId = idea.Id,
            ProfileVersion = profile.Version,
            Symbol = idea.Symbol,
            Side = idea.Side,
            UtcDay = day,
            Quantity = quantity,
            ReferencePrice = idea.CandleClose,
            StopPrice = stopPrice,
            TargetPrice = targetPrice,
            Until = until,
            FundingInterval = rules.FundingInterval,
            DecidedAt = decided,
            DueAt = due,
            Deadline = due + profile.AttemptTimeout,
            DecisionBid = book!.BestBid,
            DecisionAsk = book.BestAsk,
            DecisionPrice = check.Fill!.Average,
            DecisionBookAt = book.ExchangeAt,
            Requests = 1
        });
    }

    // ---- Entries ---------------------------------------------------------------------------------------------------------

    // The first fit snapshot asked after the delay prices the attempt (design.md, decision 3): the quantity of the admission,
    // checked again for freshness, the levels, the move of the price and the depth. A move past the price, a level crossed or
    // too little depth end the attempt unfilled; no fresh snapshot is asked again until the attempt expires.
    private async Task EnterAsync(CandidateAttempt attempt, CancellationToken cancellationToken)
    {
        CandidateProfile profile = await ProfileAsync(attempt.ProfileVersion, cancellationToken);
        DateTimeOffset now = _time.GetUtcNow();
        if (now > attempt.Deadline)
        {
            await EndAsync(attempt, CandidateAttemptState.Expired, CandidateReasons.Expired, now, cancellationToken);
            return;
        }

        if (attempt.Until - now < profile.MinTimeLeft)
        {
            await EndAsync(attempt, CandidateAttemptState.Unfilled, CandidateReasons.TimeShort, now, cancellationToken);
            return;
        }

        if (await _ideas.FindAsync(attempt.IdeaId, cancellationToken) is not { State: IdeaState.Open })
        {
            await EndAsync(attempt, CandidateAttemptState.Unfilled, CandidateReasons.IdeaClosed, now, cancellationToken);
            return;
        }

        (OrderBookSnapshot? book, bool asked) = await BookAsync(attempt.Symbol, profile.BookDepth, cancellationToken);
        if (!asked)
        {
            return;
        }

        attempt.Requests++;
        CandidateCheck check = CandidateRules.Check(profile, book, attempt.Side, attempt.Quantity, attempt.ReferencePrice, attempt.StopPrice, attempt.TargetPrice);
        if (check.Passed)
        {
            attempt.State = CandidateAttemptState.Open;
            attempt.EntryRequestedAt = book!.RequestedAt;
            attempt.EntryExchangeAt = book.ExchangeAt;
            attempt.EntryReceivedAt = book.ReceivedAt;
            attempt.EntryPrice = check.Fill!.Average;
            attempt.EntryBest = check.Fill.Best;
            attempt.ReasonCode = CandidateReasons.Filled.Code;
            attempt.CheckedUntil = attempt.FirstMinute;
            await _candidates.SaveAttemptAsync(attempt, cancellationToken);
            return;
        }

        if (check.Transient)
        {
            attempt.ReasonCode = check.Reason!.Code;
            await _candidates.SaveAttemptAsync(attempt, cancellationToken);
            return;
        }

        await EndAsync(attempt, CandidateAttemptState.Unfilled, check.Reason!, _time.GetUtcNow(), cancellationToken);
    }

    // ---- Positions -------------------------------------------------------------------------------------------------------

    // An open virtual position (design.md, decision 4): its closed minutes walked from the first whole minute of the entry for
    // the stop and the target, the end with no earlier trigger exits by time; the exit is priced by the first snapshot with
    // the depth of the other side for the whole quantity asked after the close of the minute of the trigger or the end and
    // within the window of the exit — a window that passed while nobody followed is not opened again —; the result waits
    // for the payments of funding. A hole of minutes, a window with no fit snapshot or missing payments end it short of data.
    private async Task FollowAsync(CandidateAttempt attempt, CancellationToken cancellationToken)
    {
        CandidateProfile profile = await ProfileAsync(attempt.ProfileVersion, cancellationToken);
        DateTimeOffset now = _time.GetUtcNow();
        if (attempt.TriggerAt is null)
        {
            // The end came: the exit is priced at once, its reason is settled when the minutes up to the end come.
            if (attempt.ExitPrice is null && now >= attempt.Until && now <= attempt.Until + profile.ExitWindow)
            {
                await PriceExitAsync(attempt, profile, cancellationToken);
            }

            if (!await WalkAsync(attempt, now, cancellationToken))
            {
                return;
            }

            if (attempt.TriggerAt is null)
            {
                if (now > attempt.Until + profile.FundingWait)
                {
                    await EndAsync(attempt, CandidateAttemptState.Insufficient, CandidateReasons.MinutesGap, now, cancellationToken);
                }
                else
                {
                    await _candidates.SaveAttemptAsync(attempt, cancellationToken);
                }

                return;
            }
        }

        DateTimeOffset trigger = attempt.TriggerAt!.Value;
        if (attempt.ExitPrice is { } && attempt.ExitRequestedAt is { } requested && (requested < trigger || requested > trigger + profile.ExitWindow))
        {
            await EndAsync(attempt, CandidateAttemptState.Insufficient, CandidateReasons.ExitWindow, now, cancellationToken);
            return;
        }

        if (attempt.ExitPrice is null)
        {
            if (now > trigger + profile.ExitWindow)
            {
                await EndAsync(attempt, CandidateAttemptState.Insufficient, CandidateReasons.ExitWindow, now, cancellationToken);
                return;
            }

            if (!await PriceExitAsync(attempt, profile, cancellationToken))
            {
                await _candidates.SaveAttemptAsync(attempt, cancellationToken);
                return;
            }
        }

        await CloseAsync(attempt, profile, cancellationToken);
    }

    // The minutes from the first not walked yet, once one may have closed; false when the attempt ended or was moved by
    // another writer.
    private async Task<bool> WalkAsync(CandidateAttempt attempt, DateTimeOffset now, CancellationToken cancellationToken)
    {
        DateTimeOffset from = attempt.CheckedUntil ?? attempt.FirstMinute;
        DateTimeOffset before = Floor(now < attempt.Until ? now : attempt.Until);
        if (before <= from || await InstrumentAsync(attempt.Symbol, cancellationToken) is not { } instrument)
        {
            return true;
        }

        RecentRead<HistoryCandle> read;
        try
        {
            read = await _history.Candles(instrument, OneMinute, before, (int)((before - from) / OneMinute), cancellationToken);
        }
        catch (HistoryUnavailableException exception)
        {
            _logger?.LogWarning(exception, "The minutes of {Symbol} for the virtual position {Attempt} are not read now.", attempt.Symbol, attempt.Id);
            return true;
        }

        if (read.Loading)
        {
            return true;
        }

        MinuteScan scan = CandidateRules.Scan(attempt.Side, attempt.StopPrice, attempt.TargetPrice, attempt.Until, from, read.Items.Select(candle => candle.ToClosedCandle(OneMinute)), read.Coverage);
        if (scan.Gap)
        {
            await EndAsync(attempt, CandidateAttemptState.Insufficient, CandidateReasons.MinutesGap, now, cancellationToken);
            return false;
        }

        attempt.CheckedUntil = scan.CheckedUntil;
        if (scan.Reason != ExitReason.None)
        {
            attempt.ExitReason = scan.Reason;
            attempt.Ambiguous = scan.Ambiguous;
            attempt.TriggerAt = scan.TriggerAt;
        }

        return true;
    }

    // A snapshot of the other side for the whole quantity; false when none fit now.
    private async Task<bool> PriceExitAsync(CandidateAttempt attempt, CandidateProfile profile, CancellationToken cancellationToken)
    {
        (OrderBookSnapshot? book, bool asked) = await BookAsync(attempt.Symbol, profile.BookDepth, cancellationToken);
        if (!asked)
        {
            return false;
        }

        attempt.Requests++;
        if (CandidateRules.BookProblem(book, profile.MaxBookAge) is not null)
        {
            return false;
        }

        BookFill fill = CandidateRules.Fill(CandidateRules.Taken(book!, attempt.Side, exit: true), attempt.Quantity);
        if (!fill.Covered)
        {
            return false;
        }

        attempt.ExitRequestedAt = book!.RequestedAt;
        attempt.ExitExchangeAt = book.ExchangeAt;
        attempt.ExitReceivedAt = book.ReceivedAt;
        attempt.ExitPrice = fill.Average;
        return true;
    }

    // The result once the payments between the two executions are known (design.md, decision 4); short of them after the
    // wait of the profile, the position has no result.
    private async Task CloseAsync(CandidateAttempt attempt, CandidateProfile profile, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        DateTimeOffset entryAt = attempt.EntryReceivedAt!.Value;
        DateTimeOffset exitAt = attempt.ExitReceivedAt!.Value;
        IReadOnlyList<FundingPayment>? payments = await PaymentsAsync(attempt.Symbol, entryAt, exitAt, cancellationToken);
        if (payments is null || !CandidateRules.FundingComplete(entryAt, exitAt, payments, attempt.FundingInterval))
        {
            if (now > exitAt + profile.FundingWait)
            {
                await EndAsync(attempt, CandidateAttemptState.Insufficient, CandidateReasons.FundingGap, now, cancellationToken);
            }
            else
            {
                await _candidates.SaveAttemptAsync(attempt, cancellationToken);
            }

            return;
        }

        CandidateOutcome outcome = CandidateRules.Outcome(profile, attempt.Side, attempt.Quantity, attempt.EntryPrice!.Value, attempt.ExitPrice!.Value, attempt.StopPrice, entryAt, exitAt, payments);
        attempt.Gross = outcome.Gross;
        attempt.Fees = outcome.Fees;
        attempt.Funding = outcome.Funding;
        attempt.Net = outcome.Net;
        attempt.NetBps = outcome.NetBps;
        attempt.NetR = outcome.NetR;
        attempt.Reserve = profile.ExtraCostBps / 10_000m * attempt.Quantity * attempt.EntryPrice!.Value;
        await EndAsync(attempt, CandidateAttemptState.Closed, CandidateReasons.Closed, now, cancellationToken);
    }

    private async Task<IReadOnlyList<FundingPayment>?> PaymentsAsync(string symbol, DateTimeOffset entryAt, DateTimeOffset exitAt, CancellationToken cancellationToken)
    {
        if (await InstrumentAsync(symbol, cancellationToken) is not { } instrument)
        {
            return null;
        }

        try
        {
            RecentRead<HistoryPayment> read = await _history.Funding(instrument, entryAt, exitAt + TimeSpan.FromSeconds(1), cancellationToken);
            return read.Loading ? null : [.. read.Items.Select(payment => payment.ToFundingPayment())];
        }
        catch (HistoryUnavailableException exception)
        {
            _logger?.LogWarning(exception, "The funding of {Symbol} is not read now.", symbol);
            return null;
        }
    }

    // An end of the attempt; a short of data has no result, not a zero.
    private async Task EndAsync(CandidateAttempt attempt, CandidateAttemptState state, CandidateReason reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        attempt.State = state;
        attempt.ReasonCode = reason.Code;
        attempt.FinishedAt = now;
        if (state != CandidateAttemptState.Closed)
        {
            attempt.Gross = null;
            attempt.Fees = null;
            attempt.Funding = null;
            attempt.Net = null;
            attempt.NetBps = null;
            attempt.NetR = null;
            attempt.Reserve = null;
        }

        if (!await _candidates.SaveAttemptAsync(attempt, cancellationToken))
        {
            _logger?.LogInformation("The attempt {Attempt} was moved by another writer first.", attempt.Id);
        }
    }

    // ---- Reads -----------------------------------------------------------------------------------------------------------

    private async Task<(OrderBookSnapshot? Book, bool Asked)> BookAsync(string symbol, int depth, CancellationToken cancellationToken)
    {
        if (!Budget.TryTake())
        {
            return (null, false);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Settings.RequestTimeout);
        try
        {
            return (await _books.OrderBookAsync(symbol, depth, limit.Token), true);
        }
        catch (ExchangeUnavailableException exception)
        {
            Budget.Pause(Settings.LimitPause);
            _logger?.LogWarning(exception, "The book of {Symbol} is not available; the requests pause for {Pause}.", symbol, Settings.LimitPause);
            return (null, true);
        }
        catch (ExchangeException exception)
        {
            _logger?.LogWarning(exception, "The book of {Symbol} was refused.", symbol);
            return (null, true);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger?.LogWarning("The book of {Symbol} did not come within {Limit}.", symbol, Settings.RequestTimeout);
            return (null, true);
        }
    }

    // The rules of the pair, kept for an hour; not known when they were never read and cannot be read now.
    private async Task<(PairRules? Rules, bool Known)> RulesAsync(string symbol, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        bool held = _rules.TryGetValue(symbol, out (PairRules? Rules, DateTimeOffset At) known);
        if (held && now - known.At < RulesAge)
        {
            return (known.Rules, true);
        }

        if (!Budget.TryTake())
        {
            return (known.Rules, held);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Settings.RequestTimeout);
        try
        {
            PairRules? rules = await _market.RulesAsync(symbol, limit.Token);
            _rules[symbol] = (rules, now);
            return (rules, true);
        }
        catch (ExchangeUnavailableException exception)
        {
            Budget.Pause(Settings.LimitPause);
            _logger?.LogWarning(exception, "The rules of {Symbol} are not available; the requests pause for {Pause}.", symbol, Settings.LimitPause);
            return (known.Rules, held);
        }
        catch (ExchangeException exception)
        {
            _logger?.LogWarning(exception, "The rules of {Symbol} were refused.", symbol);
            return (known.Rules, held);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (known.Rules, held);
        }
    }

    private async Task<string?> InstrumentAsync(string symbol, CancellationToken cancellationToken)
    {
        if (_time.GetUtcNow() - _instrumentsAt > CatalogAge || !_instruments.ContainsKey(symbol))
        {
            try
            {
                _instruments = (await _catalog.LinearUsdtPerpetuals(cancellationToken)).ToDictionary(pair => pair.Symbol, pair => pair.Id, StringComparer.Ordinal);
                _instrumentsAt = _time.GetUtcNow();
            }
            catch (HistoryUnavailableException exception)
            {
                _logger?.LogWarning(exception, "The catalog of pairs is not read now.");
            }
        }

        return _instruments.GetValueOrDefault(symbol);
    }

    private async Task<CandidateProfile> ProfileAsync(string version, CancellationToken cancellationToken)
    {
        if (_profiles.TryGetValue(version, out CandidateProfile? known))
        {
            return known;
        }

        string content = await _candidates.ProfileAsync(version, cancellationToken) ?? throw new InvalidOperationException($"The profile of candidates {version} is not kept.");
        CandidateProfile profile = CandidateProfileJson.Deserialize(content);
        _profiles[version] = profile;
        return profile;
    }

    private static DateTimeOffset Floor(DateTimeOffset moment)
    {
        return new DateTimeOffset(moment.UtcTicks - moment.UtcTicks % TimeSpan.TicksPerMinute, TimeSpan.Zero);
    }
}
