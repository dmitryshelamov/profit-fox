namespace ProfitFox.Application.Services.Market;

/// <summary>
///     The answers of the market-data service for the page of a pair kept in the memory of the process of the API (change
///     redesign-pair-page, design.md, decision 6): an answer is kept for the time its request gives; one read serves all who
///     ask while it goes; a failure, or an answer that the service still loads, is kept no longer than
///     <see cref="BriefKeep" />. The page asks every 15 seconds, in several tabs, while the data change more slowly.
/// </summary>
/// <remarks>
///     The read is shared and runs without the cancellation of the request that started it: a request cancelled stops
///     waiting, the read goes on for the others. Its own limit — that of the reads of the page — bounds it.
///     <para>
///     The answers out of time leave the memory on every read that does not find its answer (review of group 6): the keys
///     — the pairs and the pages of their charts — grow with every page, and the memory holds only those asked within their
///     time. <see cref="Most" /> stays as a guard: past it the oldest answers go, even in time. An answer of a page of the
///     chart is 500 points of about 72 bytes — some 36 KB —, so the most of 500 answers is some 18 MB.
///     </para>
/// </remarks>
public sealed class AnswerMemory(TimeProvider time, int most = AnswerMemory.DefaultMost)
{
    /// <summary>
    ///     The most answers kept by default.
    /// </summary>
    public const int DefaultMost = 500;

    /// <summary>
    ///     How long a failure and an answer still loading are kept.
    /// </summary>
    public static readonly TimeSpan BriefKeep = TimeSpan.FromSeconds(5);

    /// <summary>
    ///     How long a read may be under way before it is left (closing review of group 11): the next request starts a new read
    ///     and does not wait for one that hangs past the limits of its steps.
    /// </summary>
    public static readonly TimeSpan Stale = TimeSpan.FromMinutes(2);

    /// <summary>
    ///     The key of the oldest read under way and how long it has been, or null with none: what the journal tells when a
    ///     request of the page of a pair runs out of its time.
    /// </summary>
    public (string Key, TimeSpan Age)? Oldest()
    {
        lock (_lock)
        {
            DateTimeOffset now = time.GetUtcNow();
            KeyValuePair<string, Entry>? oldest = _entries.Where(pair => pair.Value.Until is null).OrderBy(pair => pair.Value.Made).Cast<KeyValuePair<string, Entry>?>().FirstOrDefault();
            return oldest is { } found ? (found.Key, now - found.Value.Made) : null;
        }
    }

    private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
    private readonly Lock _lock = new Lock();

    /// <summary>
    ///     The answer of <paramref name="key" />: the one kept, or the one of <paramref name="read" />, kept for
    ///     <paramref name="keep" />, or for <see cref="BriefKeep" /> when it fails or when <paramref name="brief" /> says so.
    /// </summary>
    public async Task<T> Get<T>(string key, TimeSpan keep, Func<Task<T>> read, Func<T, bool>? brief, CancellationToken cancellation)
    {
        Entry entry;
        lock (_lock)
        {
            DateTimeOffset now = time.GetUtcNow();
            if (!_entries.TryGetValue(key, out Entry? kept) || kept.Expired(now))
            {
                foreach (string old in _entries.Where(pair => pair.Value.Expired(now)).Select(pair => pair.Key).ToList())
                {
                    _entries.Remove(old);
                }

                kept = new Entry { Made = now };
                _entries[key] = kept;
                while (_entries.Count > most)
                {
                    _entries.Remove(_entries.MinBy(pair => pair.Value.Made).Key);
                }

                kept.Answer = Run(kept, keep, read, brief);
            }

            entry = kept;
        }

        return (T)(await entry.Answer.WaitAsync(cancellation))!;
    }

    /// <summary>
    ///     The most answers kept.
    /// </summary>
    public int Most => most;

    /// <summary>
    ///     The keys of the answers kept now.
    /// </summary>
    internal IReadOnlyList<string> Keys
    {
        get
        {
            lock (_lock)
            {
                return [.. _entries.Keys];
            }
        }
    }

    private async Task<object?> Run<T>(Entry entry, TimeSpan keep, Func<Task<T>> read, Func<T, bool>? brief)
    {
        // The read starts after the lock is left (review of group 11): the part of a read before its first wait — a client that
        // blocks, a lock of its own — holds no other key, and no request of another pair waits for it.
        await Task.Yield();
        try
        {
            T answer = await read();
            Close(entry, brief?.Invoke(answer) == true ? BriefKeep : keep);
            return answer;
        }
        catch
        {
            Close(entry, BriefKeep);
            throw;
        }
    }

    private void Close(Entry entry, TimeSpan keep)
    {
        lock (_lock)
        {
            entry.Until = time.GetUtcNow() + keep;
        }
    }

    // An answer kept: the read, and once it ended, until when it holds.
    private sealed class Entry
    {
        public DateTimeOffset Made { get; init; }

        public Task<object?> Answer { get; set; } = Task.FromResult<object?>(null);

        public DateTimeOffset? Until { get; set; }

        public bool Expired(DateTimeOffset now)
        {
            return Until is { } until ? now >= until : now - Made > Stale;
        }
    }
}
