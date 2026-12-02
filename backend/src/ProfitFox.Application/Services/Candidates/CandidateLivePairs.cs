using System.Collections.Concurrent;

using Microsoft.Extensions.Logging;

using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Entities.Candidates;
using ProfitFox.Domain.Services.Candidates;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Application.Services.Candidates;

/// <summary>
///     The first public trade of a pair at the stop or the target of an open position (change use-live-book-in-candidate-pilot,
///     design.md, decision 3): when the exchange made it, its price, the level, and the book read on the thread of the trade
///     right after it — null when the book was not fit then or did not yet show the trade (its last change on the clock of
///     the exchange is before the trade).
/// </summary>
public sealed record CandidateTrigger(DateTimeOffset At, decimal Price, ExitReason Reason, OrderBookSnapshot? Book);

/// <summary>
///     How the live pairs are kept (design.md, decision 2): at most <paramref name="MaxSubscriptions" /> at once, at most
///     <paramref name="MaxOpeningsPerPass" /> new ones a pass, a book not synced for <paramref name="MaxUnsynced" /> opened
///     anew, an opening given up after <paramref name="OpenTimeout" />.
/// </summary>
public sealed record CandidateLiveLimits(int MaxSubscriptions, int MaxOpeningsPerPass, TimeSpan MaxUnsynced, TimeSpan OpenTimeout);

/// <summary>
///     The live pairs of the pilot (change use-live-book-in-candidate-pilot, design.md, decisions 1–3): the subscriptions to the
///     book and the trades of the pairs the pilot has work on — opened by need, at most a limit at once, closed a minute after
///     the last need —, when the trades of each pair have flowed without a break since, and the watches of the open positions:
///     the trade handler of the pair compares each trade it gets after the watch began with the levels of the position and
///     keeps the first one at a level with the book right after it. Held by the processor that holds the lease; disposing of it closes every
///     subscription.
/// </summary>
public sealed class CandidateLivePairs(ILivePairFeed feed, TimeProvider time, ILogger? logger = null) : IAsyncDisposable
{
    /// <summary>
    ///     How long a subscription no longer needed stays open.
    /// </summary>
    public static readonly TimeSpan Linger = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan RetryPause = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<string, Live> _pairs = new ConcurrentDictionary<string, Live>(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _refused = new ConcurrentDictionary<string, DateTimeOffset>(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, PositionWatch> _watches = new ConcurrentDictionary<Guid, PositionWatch>();

    /// <summary>
    ///     The pairs with a subscription, open or opening.
    /// </summary>
    public IReadOnlyCollection<string> Symbols => [.. _pairs.Keys];

    /// <summary>
    ///     Brings the subscriptions to the pairs <paramref name="needed" />, the first the most needed: a subscription no longer
    ///     needed closes a minute after its last need, or at once when a needed pair waits for its place; a subscription the
    ///     exchange closed for good, or whose book of a needed pair has not been synced for the limit, opens anew; the missing
    ///     ones open while there are fewer than the limit, at most a few a pass, the most needed first. A pair the exchange
    ///     refused is asked again after a pause.
    /// </summary>
    public async Task KeepAsync(IReadOnlyList<string> needed, CandidateLiveLimits limits, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        var wanted = new HashSet<string>(needed, StringComparer.Ordinal);
        foreach (Live live in _pairs.Values)
        {
            bool needs = wanted.Contains(live.Symbol);
            if (needs)
            {
                live.NeededAt = now;
            }

            if (live.Broken || now - live.NeededAt >= Linger || (needs && live.Stuck(now, limits.MaxUnsynced)))
            {
                await CloseAsync(live);
            }
        }

        List<string> missing = [.. needed.Distinct(StringComparer.Ordinal).Where(symbol => !_pairs.ContainsKey(symbol) && !(_refused.TryGetValue(symbol, out DateTimeOffset refused) && now - refused < RetryPause)).Take(limits.MaxOpeningsPerPass)];
        foreach (Live idle in _pairs.Values.Where(live => !wanted.Contains(live.Symbol)).OrderBy(live => live.NeededAt).Take(Math.Max(0, _pairs.Count + missing.Count - limits.MaxSubscriptions)).ToList())
        {
            await CloseAsync(idle);
        }

        List<Live> opening = [];
        foreach (string symbol in missing.Take(Math.Max(0, limits.MaxSubscriptions - _pairs.Count)))
        {
            var live = new Live(this, symbol, now);
            if (_pairs.TryAdd(symbol, live))
            {
                opening.Add(live);
            }
        }

        await Task.WhenAll(opening.Select(live => OpenAsync(live, limits.OpenTimeout, cancellationToken)));
    }

    /// <summary>
    ///     The fit book of the pair with at most <paramref name="depth" /> levels a side, or why there is none: no subscription
    ///     of the pair, a subscription not synced, or an empty or crossed book.
    /// </summary>
    public (OrderBookSnapshot? Book, CandidateReason? Problem) Book(string symbol, int depth)
    {
        if (!_pairs.TryGetValue(symbol, out Live? live) || live.Pair is not { } pair)
        {
            return (null, CandidateReasons.BookUnavailable);
        }

        OrderBookSnapshot? book = pair.Book(depth);
        return book is null ? (null, CandidateReasons.BookUnsynced) : (book, CandidateRules.BookProblem(book));
    }

    /// <summary>
    ///     Since when the trades of the pair have come without a break: since the subscription opened or its connection came
    ///     back; null while there is no subscription or its connection is lost.
    /// </summary>
    public DateTimeOffset? AliveSince(string symbol)
    {
        return _pairs.TryGetValue(symbol, out Live? live) && live.Pair is not null ? live.Since : null;
    }

    /// <summary>
    ///     Watches the trades of the pair of a position for its stop and target (review finding 1): every trade the handler gets
    ///     from now on counts, whatever the clock of the exchange says of it against that of the process, up to the end of the
    ///     position; a watch already kept stays as it is. The entry begins it before it reads its book; a watch begun after a
    ///     restart leaves the trades before it to the check of the closed minutes.
    /// </summary>
    public void Watch(CandidateAttempt attempt, int depth)
    {
        _watches.GetOrAdd(attempt.Id, _ => new PositionWatch(attempt.Symbol, attempt.Side, attempt.StopPrice, attempt.TargetPrice, attempt.Until, depth));
    }

    /// <summary>
    ///     The first trade at a level the watch of the attempt saw; null when none, or with no watch.
    /// </summary>
    public CandidateTrigger? Seen(Guid attemptId)
    {
        return _watches.TryGetValue(attemptId, out PositionWatch? watch) ? watch.Trigger : null;
    }

    /// <summary>
    ///     Stops watching the attempt.
    /// </summary>
    public void Forget(Guid attemptId)
    {
        _watches.TryRemove(attemptId, out _);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (Live live in _pairs.Values)
        {
            await CloseAsync(live);
        }

        _watches.Clear();
    }

    private async Task OpenAsync(Live live, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            ILivePair pair = await feed.OpenAsync(live.Symbol, live.OnTrade, live.OnState, limit.Token);
            live.Opened(pair, time.GetUtcNow());
            if (!_pairs.TryGetValue(live.Symbol, out Live? kept) || !ReferenceEquals(kept, live))
            {
                await pair.DisposeAsync();
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Refused, not opened in time, or failed otherwise: the pair is asked again after the pause, never left opening.
            logger?.LogWarning(exception, "The book and the trades of {Symbol} did not open for the pilot of candidates.", live.Symbol);
            _refused[live.Symbol] = time.GetUtcNow();
            _pairs.TryRemove(new KeyValuePair<string, Live>(live.Symbol, live));
        }
    }

    private async Task CloseAsync(Live live)
    {
        if (!_pairs.TryRemove(new KeyValuePair<string, Live>(live.Symbol, live)))
        {
            return;
        }

        if (live.Pair is { } pair)
        {
            try
            {
                await pair.DisposeAsync();
            }
            catch (Exception exception)
            {
                logger?.LogWarning(exception, "The subscription of {Symbol} of the pilot of candidates did not close cleanly.", live.Symbol);
            }
        }
    }

    private void OnTrade(Live live, PublicTrade trade)
    {
        foreach (PositionWatch watch in _watches.Values)
        {
            if (watch.Symbol == live.Symbol)
            {
                watch.See(trade, live.Pair);
            }
        }
    }

    // A subscription of a pair: its state as the stream tells it.
    private sealed class Live(CandidateLivePairs owner, string symbol, DateTimeOffset neededAt)
    {
        private readonly Lock _gate = new Lock();
        private bool _lost;
        private DateTimeOffset? _since;

        public string Symbol { get; } = symbol;

        public ILivePair? Pair { get; private set; }

        public DateTimeOffset? Since
        {
            get
            {
                lock (_gate)
                {
                    return _since;
                }
            }
        }

        public DateTimeOffset NeededAt { get; set; } = neededAt;

        private DateTimeOffset? _unsyncedFrom;

        /// <summary>
        ///     Whether the book has not been synced for <paramref name="limit" />, or was closed for good.
        /// </summary>
        public bool Stuck(DateTimeOffset now, TimeSpan limit)
        {
            if (Pair is not { } pair)
            {
                return false;
            }

            if (pair.Closed)
            {
                return true;
            }

            if (pair.Synced)
            {
                _unsyncedFrom = null;
                return false;
            }

            _unsyncedFrom ??= now;
            return now - _unsyncedFrom.Value >= limit;
        }

        /// <summary>
        ///     The exchange closed the subscription for good: it is opened anew.
        /// </summary>
        public bool Broken { get; private set; }

        public void Opened(ILivePair pair, DateTimeOffset now)
        {
            lock (_gate)
            {
                Pair = pair;
                _since = _lost ? null : now;
            }
        }

        public void OnTrade(PublicTrade trade)
        {
            owner.OnTrade(this, trade);
        }

        public void OnState(ExchangeStreamState state)
        {
            lock (_gate)
            {
                switch (state)
                {
                    case ExchangeStreamState.Lost:
                        _lost = true;
                        _since = null;
                        break;
                    case ExchangeStreamState.Restored:
                        _lost = false;
                        _since = Pair is null ? null : owner.Now();
                        break;
                    default:
                        _lost = true;
                        _since = null;
                        Broken = true;
                        break;
                }
            }
        }
    }

    private DateTimeOffset Now()
    {
        return time.GetUtcNow();
    }

    // The watch of a position: the first trade the handler gets after it began and made before the end at a level, with the
    // book read right after it when that book already shows the trade.
    private sealed class PositionWatch(string symbol, EntrySide side, decimal stop, decimal target, DateTimeOffset until, int depth)
    {
        private readonly Lock _gate = new Lock();
        private CandidateTrigger? _trigger;

        public string Symbol { get; } = symbol;

        public CandidateTrigger? Trigger
        {
            get
            {
                lock (_gate)
                {
                    return _trigger;
                }
            }
        }

        public void See(PublicTrade trade, ILivePair? pair)
        {
            if (trade.At >= until)
            {
                return;
            }

            ExitReason reason = CandidateRules.Trigger(side, stop, target, trade.Price);
            if (reason == ExitReason.None)
            {
                return;
            }

            lock (_gate)
            {
                if (_trigger is null)
                {
                    // The book and the trades are two topics: a book whose last change is before the trade may not show it yet
                    // (review finding 2), so the exit waits for a later one.
                    OrderBookSnapshot? book = pair?.Book(depth);
                    _trigger = new CandidateTrigger(trade.At, trade.Price, reason, book is not null && book.ExchangeAt >= trade.At ? book : null);
                }
            }
        }
    }
}
