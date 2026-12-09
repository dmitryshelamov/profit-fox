namespace ProfitFox.Presentation.Logging;

/// <summary>
///     When a failed read of the market-data service is written to the journal (change redesign-pair-page, review of the
///     stand): once a minute for each route, with its stack in that entry; a page open while the service is down asks every
///     few seconds, and each request would write a warning with its stack otherwise.
/// </summary>
public sealed class MarketDataJournal(TimeProvider time)
{
    /// <summary>
    ///     How often a route is written.
    /// </summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    private readonly Dictionary<string, DateTimeOffset> _written = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>
    ///     Whether the failure of <paramref name="route" /> is written now; the next one of the same route a minute later.
    /// </summary>
    public bool Due(string route)
    {
        DateTimeOffset now = time.GetUtcNow();
        lock (_gate)
        {
            if (_written.TryGetValue(route, out DateTimeOffset last) && now - last < Every)
            {
                return false;
            }

            _written[route] = now;
            return true;
        }
    }
}
