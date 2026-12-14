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
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Application.Services.Candidates;

/// <summary>
///     The processor of the pilot (change add-idea-candidate-shadow, design.md, decisions 2–4; change
///     use-live-book-in-candidate-pilot, design.md, decisions 1–4): a pass first follows the open virtual positions, then brings
///     the live subscriptions of the book and the trades to the pairs it has work on, then enters the attempts whose delay is
///     over, then decides the groups whose window of collection ended. The book comes from the memory of the subscription, the
///     stop and the target from the trades, the closed minutes check where the trades were not seen; the rules of the pairs
///     are the only requests, at most <see cref="CandidateSettings.Parallelism" /> at once, each within
///     <see cref="CandidateSettings.RequestTimeout" />, under one budget a minute. Every write is a transition that holds once,
///     so a pass repeated by another Worker after a failure writes nothing twice. Only public data: no key, no account, no
///     order. Disposing of it closes the subscriptions.
/// </summary>
public sealed class CandidateProcessor : IAsyncDisposable
{
    private static readonly TimeSpan OneMinute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CatalogAge = TimeSpan.FromHours(1);
    private static readonly TimeSpan RulesAge = TimeSpan.FromHours(1);

    private readonly ICandidateRepository _candidates;
    private readonly IIdeaRepository _ideas;
    private readonly CandidateLivePairs _live;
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
        ILivePairFeed feed,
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
        _live = new CandidateLivePairs(feed, time, logger);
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

    /// <summary>
    ///     The pairs the processor holds a subscription of.
    /// </summary>
    public IReadOnlyCollection<string> Subscriptions => _live.Symbols;

    private CandidateSettings Settings => _pilot.Settings;

    /// <summary>
    ///     One pass; true when work is left — an event with no decision, an active attempt or a subscription to close.
    /// </summary>
    public async Task<bool> PassAsync(CancellationToken cancellationToken)
    {
        if (_pilot.Profile is not null && !_pilot.Registered)
        {
            await _pilot.RegisterAsync(_candidates, _logger, cancellationToken);
        }

        IReadOnlyList<CandidateAttempt> open = await _candidates.AttemptsAsync([CandidateAttemptState.Open], cancellationToken);
        IReadOnlyList<CandidateAttempt> waiting = await _candidates.AttemptsAsync([CandidateAttemptState.Waiting], cancellationToken);
        IReadOnlyList<CandidateEvent> pending = await _candidates.PendingAsync(Settings.BatchSize, cancellationToken);

        // The open positions first: a pair that takes its time to open does not hold their exits back (review finding 5). The
        // pairs needed are counted before, so a position that exits in this pass keeps its pair for the minute after.
        IReadOnlyList<string> needed = await NeededAsync(open, waiting, pending, cancellationToken);
        await ForEach(open, FollowAsync, cancellationToken);
        await _live.KeepAsync(
            needed,
            new CandidateLiveLimits(Settings.MaxSubscriptions, Settings.MaxOpeningsPerPass, Settings.MaxUnsynced, Settings.RequestTimeout),
            cancellationToken);
        DateTimeOffset now = _time.GetUtcNow();
        await ForEach([.. waiting.Where(attempt => attempt.DueAt <= now)], EnterAsync, cancellationToken);
        await ForEach([.. pending.GroupBy(item => (item.Symbol, item.Moment)).Select(group => group.Key)], DecideAsync, cancellationToken);
        return await _candidates.AnyWorkAsync(cancellationToken) || _live.Symbols.Count > 0;
    }

    public ValueTask DisposeAsync()
    {
        return _live.DisposeAsync();
    }

    // The pairs that may need the book or the trades (design.md, decision 2), the most needed first: those of the open
    // positions not priced out yet, of the attempts waiting for their entry, and of the events waiting for a decision whose
    // pair holds no attempt and whose day has a place — the others are decided without a book.
    private async Task<IReadOnlyList<string>> NeededAsync(IReadOnlyList<CandidateAttempt> open, IReadOnlyList<CandidateAttempt> waiting, IReadOnlyList<CandidateEvent> pending, CancellationToken cancellationToken)
    {
        List<string> needed = [.. open.Where(attempt => attempt.ExitPrice is null).Select(attempt => attempt.Symbol), .. waiting.Select(attempt => attempt.Symbol)];
        if (!_pilot.Enabled || pending.Count == 0)
        {
            return needed;
        }

        DateTimeOffset now = _time.GetUtcNow();
        var busy = new HashSet<string>([.. open.Select(attempt => attempt.Symbol), .. waiting.Select(attempt => attempt.Symbol)], StringComparer.Ordinal);
        int used = await _candidates.UsedAsync(DateOnly.FromDateTime(now.UtcDateTime), cancellationToken);
        foreach (CandidateEvent item in pending.OrderBy(item => item.AvailableAt))
        {
            CandidateProfile profile = await ProfileAsync(item.ProfileVersion, cancellationToken);
            if (!busy.Contains(item.Symbol) && used < profile.MaxAttemptsPerUtcDay && now - item.Moment <= profile.MaxIdeaAge)
            {
                needed.Add(item.Symbol);
            }
        }

        return [.. needed.Distinct(StringComparer.Ordinal)];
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
    // pair holds no attempt, the day has a place, the pair trades, and a fit live book allows the quantity of the notional
    // with the limits of the profile. A book that may pass later is read again on the next pass while the idea is fresh.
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

        (OrderBookSnapshot? book, CandidateReason? problem) = _live.Book(idea.Symbol, profile.BookDepth);
        decimal basis = problem is null ? CandidateRules.Taken(book!, idea.Side)[0].Price : idea.CandleClose;
        if (CandidateRules.Quantity(rules, profile.NotionalUsdt, basis) is not { } quantity)
        {
            return (CandidateReasons.Minimum, null);
        }

        CandidateCheck check = Check(profile, book, problem, idea.Side, quantity, idea.CandleClose, stopPrice, targetPrice);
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
            DecisionBook = book,
            Requests = 1
        });
    }

    // The check of a book read from the subscription: a missing one is the reason the subscription gave.
    private static CandidateCheck Check(CandidateProfile profile, OrderBookSnapshot? book, CandidateReason? problem, EntrySide side, decimal quantity, decimal reference, decimal stop, decimal target)
    {
        return book is null ? new CandidateCheck(problem ?? CandidateReasons.BookUnavailable, Transient: true, null) : CandidateRules.Check(profile, book, side, quantity, reference, stop, target);
    }

    // ---- Entries ---------------------------------------------------------------------------------------------------------

    // The first fit live book after the delay prices the attempt (design.md, decision 3): the quantity of the admission, the
    // levels, the move of the price and the depth. A move past the price, a level crossed or too little depth end the attempt
    // unfilled with the book of that moment; a book not fit is read again until the attempt expires. The watch of the trades
    // of the position begins before the book of the entry is read, so no trade after it is lost whatever the clocks say.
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

        // The watch begins before the book is read (review finding 1): every trade after it counts, by the order of the
        // stream, not by the clocks.
        _live.Watch(attempt, profile.BookDepth);
        (OrderBookSnapshot? book, CandidateReason? problem) = _live.Book(attempt.Symbol, profile.BookDepth);
        attempt.Requests++;
        CandidateCheck check = Check(profile, book, problem, attempt.Side, attempt.Quantity, attempt.ReferencePrice, attempt.StopPrice, attempt.TargetPrice);
        if (check.Passed)
        {
            attempt.State = CandidateAttemptState.Open;
            attempt.EntryRequestedAt = book!.ReceivedAt;
            attempt.EntryExchangeAt = book.ExchangeAt;
            attempt.EntryReceivedAt = book.ReceivedAt;
            attempt.EntryPrice = check.Fill!.Average;
            attempt.EntryBest = check.Fill.Best;
            attempt.EntryBook = book;
            attempt.WatchedUntil = book.ReceivedAt;
            attempt.ReasonCode = CandidateReasons.Filled.Code;
            if (!await _candidates.SaveAttemptAsync(attempt, cancellationToken))
            {
                _live.Forget(attempt.Id);
            }

            return;
        }

        _live.Forget(attempt.Id);
        if (check.Transient)
        {
            attempt.ReasonCode = check.Reason!.Code;
            await _candidates.SaveAttemptAsync(attempt, cancellationToken);
            return;
        }

        attempt.EntryBook = book;
        await EndAsync(attempt, CandidateAttemptState.Unfilled, check.Reason!, _time.GetUtcNow(), cancellationToken);
    }

    // ---- Positions -------------------------------------------------------------------------------------------------------

    // An open virtual position (design.md, decisions 3 and 4). Until its trigger: the first trade at the stop or the target
    // the watch saw is the trigger, priced at once by the book read right after it; a break of the trades is checked by the
    // closed minutes once the trades flow again — a touch in it, or minutes that do not come, end it short of data —; the
    // end, with the trades seen up to it, exits by time. The exit is priced by the first fit book with the depth of the other
    // side for the whole quantity within the window of the exit; then the closed minutes before the minute of the trigger
    // have to touch no level — the trades may have been lost silently — and the result waits for the payments of funding.
    private async Task FollowAsync(CandidateAttempt attempt, CancellationToken cancellationToken)
    {
        CandidateProfile profile = await ProfileAsync(attempt.ProfileVersion, cancellationToken);
        DateTimeOffset now = _time.GetUtcNow();
        if (attempt.TriggerAt is null)
        {
            _live.Watch(attempt, profile.BookDepth);
            if (_live.Seen(attempt.Id) is { } trigger)
            {
                attempt.TriggerAt = trigger.At;
                attempt.TriggerPrice = trigger.Price;
                attempt.ExitReason = trigger.Reason;
                attempt.Ambiguous = false;
                if (trigger.Book is { } book)
                {
                    Price(attempt, book);
                }
            }
            else if (!await CoverAsync(attempt, profile, now, cancellationToken))
            {
                return;
            }

            if (attempt.TriggerAt is null)
            {
                await _candidates.SaveAttemptAsync(attempt, cancellationToken);
                return;
            }
        }

        DateTimeOffset triggered = attempt.TriggerAt.Value;
        if (attempt.ExitPrice is null)
        {
            if (now > triggered + profile.ExitWindow)
            {
                await EndAsync(attempt, CandidateAttemptState.Insufficient, CandidateReasons.ExitWindow, now, cancellationToken);
                return;
            }

            // After a trade the book has to show it: one last changed before the trade, on the clock of the exchange, is not
            // taken (review finding 2). The end needs no trade.
            (OrderBookSnapshot? book, _) = _live.Book(attempt.Symbol, profile.BookDepth);
            attempt.Requests++;
            if (book is null || (attempt.TriggerPrice is not null && book.ExchangeAt < triggered) || !Price(attempt, book))
            {
                await _candidates.SaveAttemptAsync(attempt, cancellationToken);
                return;
            }
        }

        _live.Forget(attempt.Id);
        await CloseAsync(attempt, profile, cancellationToken);
    }

    // How far the trades of the pair cover the position (design.md, decision 4): while they flow without a break since the
    // last moment seen, that moment moves on to now; a break — a lost connection, a restart, another Worker — is checked by
    // the closed minutes once the trades flow again or the position ended without them. The end covered exits by time. False
    // when the attempt ended.
    private async Task<bool> CoverAsync(CandidateAttempt attempt, CandidateProfile profile, DateTimeOffset now, CancellationToken cancellationToken)
    {
        DateTimeOffset watched = attempt.WatchedUntil ?? attempt.EntryReceivedAt!.Value;
        DateTimeOffset? since = _live.AliveSince(attempt.Symbol);
        DateTimeOffset? resumed = since is { } alive ? alive > watched ? alive : null : now >= attempt.Until ? attempt.Until : null;
        if (resumed is { } end && watched < attempt.Until)
        {
            DateTimeOffset until = end < attempt.Until ? end : attempt.Until;
            MinuteCheck check = await TouchedAsync(attempt, Floor(watched), Ceiling(until), now, cancellationToken);
            switch (check)
            {
                case MinuteCheck.Touched:
                    await EndAsync(attempt, CandidateAttemptState.Insufficient, CandidateReasons.TouchInGap, now, cancellationToken);
                    return false;
                case MinuteCheck.Missing:
                    await EndAsync(attempt, CandidateAttemptState.Insufficient, CandidateReasons.MinutesGap, now, cancellationToken);
                    return false;
                case MinuteCheck.Clean:
                    watched = until;
                    break;
                default:
                    attempt.WatchedUntil = watched;
                    return true;
            }
        }

        if (since is { } flowing && flowing <= watched)
        {
            watched = now < attempt.Until ? now : attempt.Until;
        }

        attempt.WatchedUntil = watched;
        if (watched >= attempt.Until)
        {
            attempt.TriggerAt = attempt.Until;
            attempt.ExitReason = ExitReason.Time;
        }

        return true;
    }

    // The exit of the whole quantity over the depth of the other side of a fit book; false when it does not fit.
    private static bool Price(CandidateAttempt attempt, OrderBookSnapshot book)
    {
        if (CandidateRules.BookProblem(book) is not null)
        {
            return false;
        }

        BookFill fill = CandidateRules.Fill(CandidateRules.Taken(book, attempt.Side, exit: true), attempt.Quantity);
        if (!fill.Covered)
        {
            return false;
        }

        attempt.ExitRequestedAt = book.ReceivedAt;
        attempt.ExitExchangeAt = book.ExchangeAt;
        attempt.ExitReceivedAt = book.ReceivedAt;
        attempt.ExitPrice = fill.Average;
        attempt.ExitBook = book;
        return true;
    }

    // The result once the minutes before the trigger are clean and the payments between the two executions are known
    // (design.md, decision 4); short of either after the wait of the profile, the position has no result.
    private async Task CloseAsync(CandidateAttempt attempt, CandidateProfile profile, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        DateTimeOffset entryAt = attempt.EntryReceivedAt!.Value;
        DateTimeOffset exitAt = attempt.ExitReceivedAt!.Value;
        DateTimeOffset checkUntil = attempt.ExitReason == ExitReason.Time ? attempt.Until : Floor(attempt.TriggerAt!.Value);
        if (attempt.CheckedUntil is null || attempt.CheckedUntil < checkUntil)
        {
            switch (checkUntil <= attempt.FirstMinute ? MinuteCheck.Clean : await TouchedAsync(attempt, attempt.FirstMinute, checkUntil, now, cancellationToken))
            {
                case MinuteCheck.Touched:
                    await EndAsync(attempt, CandidateAttemptState.Insufficient, CandidateReasons.TouchInGap, now, cancellationToken);
                    return;
                case MinuteCheck.Missing:
                    await EndAsync(attempt, CandidateAttemptState.Insufficient, CandidateReasons.MinutesGap, now, cancellationToken);
                    return;
                case MinuteCheck.Clean:
                    attempt.CheckedUntil = checkUntil;
                    break;
                default:
                    if (now > exitAt + profile.FundingWait)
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

    // What the closed minutes from «from» to «until» say of the levels of the position: none touched; one touched; a minute
    // missing before a later one, or not come within the wait of the profile after «until»; or not all closed and come yet.
    private async Task<MinuteCheck> TouchedAsync(CandidateAttempt attempt, DateTimeOffset from, DateTimeOffset until, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (until <= from)
        {
            return MinuteCheck.Clean;
        }

        CandidateProfile profile = await ProfileAsync(attempt.ProfileVersion, cancellationToken);
        bool late = now > until + profile.FundingWait;
        if (until > Floor(now) || await InstrumentAsync(attempt.Symbol, cancellationToken) is not { } instrument)
        {
            return late ? MinuteCheck.Missing : MinuteCheck.Unknown;
        }

        RecentRead<HistoryCandle> read;
        try
        {
            read = await _history.Candles(instrument, OneMinute, until, (int)((until - from) / OneMinute), cancellationToken);
        }
        catch (HistoryUnavailableException exception)
        {
            _logger?.LogWarning(exception, "The minutes of {Symbol} for the virtual position {Attempt} are not read now.", attempt.Symbol, attempt.Id);
            return late ? MinuteCheck.Missing : MinuteCheck.Unknown;
        }

        if (read.Loading)
        {
            return late ? MinuteCheck.Missing : MinuteCheck.Unknown;
        }

        MinuteScan scan = CandidateRules.Scan(attempt.Side, attempt.StopPrice, attempt.TargetPrice, until, from, read.Items.Select(candle => candle.ToClosedCandle(OneMinute)), read.Coverage);
        return scan switch
        {
            { Gap: true } => MinuteCheck.Missing,
            { Reason: ExitReason.Stop or ExitReason.Target } => MinuteCheck.Touched,
            { Reason: ExitReason.Time } => MinuteCheck.Clean,
            _ => late ? MinuteCheck.Missing : MinuteCheck.Unknown
        };
    }

    private enum MinuteCheck
    {
        Unknown,
        Clean,
        Touched,
        Missing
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
        _live.Forget(attempt.Id);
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

    private static DateTimeOffset Ceiling(DateTimeOffset moment)
    {
        DateTimeOffset floor = Floor(moment);
        return floor == moment ? floor : floor + OneMinute;
    }
}
