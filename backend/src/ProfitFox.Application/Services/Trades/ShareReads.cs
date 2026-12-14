using System.Collections.Concurrent;

namespace ProfitFox.Application.Services.Trades;

/// <summary>
///     The reads of the accounts of T-Invest the entry dialog asks for every 5 seconds, kept 5 seconds per account (change
///     take-moex-idea-trades, design.md, decision 4); the entry itself reads all anew. One for the process.
/// </summary>
public sealed class ShareReads(TimeProvider time)
{
    public static readonly TimeSpan Keep = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<(Guid Account, string Read), (DateTimeOffset At, object? Value)> _reads = new ConcurrentDictionary<(Guid, string), (DateTimeOffset, object?)>();

    /// <summary>
    ///     The value read last for the account within <see cref="Keep" />, or read now by <paramref name="read" />.
    /// </summary>
    public async Task<T> GetAsync<T>(Guid account, string name, bool fresh, Func<Task<T>> read)
    {
        DateTimeOffset now = time.GetUtcNow();
        if (!fresh && _reads.TryGetValue((account, name), out (DateTimeOffset At, object? Value) kept) && now - kept.At < Keep && kept.Value is T value)
        {
            return value;
        }

        T fresher = await read();
        _reads[(account, name)] = (now, fresher);
        return fresher;
    }
}
