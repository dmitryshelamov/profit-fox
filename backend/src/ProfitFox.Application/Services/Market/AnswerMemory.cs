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
/// </remarks>
public sealed class AnswerMemory(TimeProvider time)
{
    /// <summary>
    ///     How long a failure and an answer still loading are kept.
    /// </summary>
    public static readonly TimeSpan BriefKeep = TimeSpan.FromSeconds(5);

    // Past this many keys the expired ones are dropped: the keys are the pairs and the pages of their charts.
    private const int Pruned = 2_000;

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
                if (_entries.Count > Pruned)
                {
                    foreach (string old in _entries.Where(pair => pair.Value.Expired(now)).Select(pair => pair.Key).ToList())
                    {
                        _entries.Remove(old);
                    }
                }

                kept = new Entry();
                _entries[key] = kept;
                kept.Answer = Run(kept, keep, read, brief);
            }

            entry = kept;
        }

        return (T)(await entry.Answer.WaitAsync(cancellation))!;
    }

    private async Task<object?> Run<T>(Entry entry, TimeSpan keep, Func<Task<T>> read, Func<T, bool>? brief)
    {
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
        public Task<object?> Answer { get; set; } = Task.FromResult<object?>(null);

        public DateTimeOffset? Until { get; set; }

        public bool Expired(DateTimeOffset now)
        {
            return Until is { } until && now >= until;
        }
    }
}
