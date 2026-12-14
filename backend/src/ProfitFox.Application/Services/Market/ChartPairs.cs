using System.Runtime.ExceptionServices;

using Microsoft.Extensions.Logging;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Services.Market;

/// <summary>
///     The pairs of the requests of the chart of a pair and of its open interest, one for the process of the API (change
///     add-ideas-and-market, task 21.5): the whole list of instruments read for each request took more than half of the time
///     of a page of <c>5m</c> or <c>1h</c>. The list read is kept for <see cref="Keep" />; one read serves all, and the
///     requests that come while it is read wait for it. A pair the list kept does not have — listed since — reads the list
///     again. The scanner and «Рынок» read the catalog as before.
/// </summary>
/// <remarks>
///     Task 22.2: the read is shared and runs without the cancellation of the request that started it — a request cancelled
///     stops waiting, the read goes on for the others, and the limit of the page bounds it (task 23.2). A failed
///     read refuses all who wait for it at once and is remembered for <see cref="Remember" />: the requests in that time get
///     the same refusal without a new read, so a catalog that hangs does not hold the requests one after another.
///     Task 23.2: the read has the limit of the reads of the page (<see cref="PageReads.Limit" />), not the minute of the
///     timeout of the client; a read out of time and the timeout of the client — a <see cref="TaskCanceledException" /> while
///     no request was cancelled — are a refusal, <see cref="HistoryUnavailableException" />, which the page gets as 502.
///     <para>
///     Change add-moex-shares, second round, finding 3: the pairs are looked up first, and the set of shares is read only for
///     a symbol that is not a pair, with the symbols of the pairs given (the catalog of Bybit is not read again). The shares
///     are kept and remembered as the pairs are, apart from them: a set of shares that fails or is slow never refuses the page
///     of a pair. A symbol that is not a pair while the set of shares cannot be read is a share of the set read before, or
///     unknown.
///     </para>
///     <para>
///     Change redesign-pair-page, defect 3a of the stand: a catalog that stops answering gives the list read last, however
///     old, with a warning in the journal; only a process that has never read it refuses with
///     <see cref="HistoryUnavailableException" />.
///     </para>
/// </remarks>
public sealed class ChartPairs(IInstrumentCatalog catalog, TimeProvider time, PageReads? reads = null, ILogger<ChartPairs>? logger = null)
{
    // How often the journal tells that the list read last stands in for a catalog that does not answer.
    private static readonly TimeSpan WarningEvery = TimeSpan.FromMinutes(1);

    private readonly ILogger<ChartPairs>? _logger = logger;
    private readonly Lock _warnedLock = new();
    private DateTimeOffset? _warned;

    /// <summary>
    ///     How long the list read is kept.
    /// </summary>
    public static readonly TimeSpan Keep = TimeSpan.FromMinutes(1);

    /// <summary>
    ///     How long a failed read is remembered.
    /// </summary>
    public static readonly TimeSpan Remember = TimeSpan.FromSeconds(5);

    private readonly PageReads _reads = reads ?? new PageReads(time);
    private readonly SharedRead _pairs = new SharedRead(time);
    private readonly SharedRead _shares = new SharedRead(time);

    /// <summary>
    ///     The pair or the share of <paramref name="symbol" />, or null when the catalog lists neither.
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The catalog of pairs did not answer.</exception>
    public async Task<Instrument?> Find(string symbol, CancellationToken cancellation)
    {
        Listed? kept = _pairs.Current;
        if (kept is not null && time.GetUtcNow() - kept.Read < Keep && kept.Instruments.TryGetValue(symbol, out Instrument? pair))
        {
            return pair;
        }

        if (_shares.Current is { } shares && time.GetUtcNow() - shares.Read < Keep && shares.Instruments.TryGetValue(symbol, out Instrument? share))
        {
            return share;
        }

        Listed listed;
        HistoryUnavailableException? standIn = null;
        try
        {
            listed = await _pairs.After(kept, () => Read("catalog", symbol, async token => await catalog.LinearUsdtPerpetuals(token))).WaitAsync(cancellation);
        }
        catch (HistoryUnavailableException exception) when (_pairs.Current is { } last)
        {
            // Defect 3a of the stand (change redesign-pair-page): a catalog that stops answering does not take the page of a
            // pair down — the list read last stands in, however old; only a process that never read it refuses.
            Warn(exception, last.Read);
            listed = last;
            standIn = exception;
        }

        if (listed.Instruments.TryGetValue(symbol, out Instrument? found))
        {
            return found;
        }

        Instrument? listedShare = await Share(symbol, listed, cancellation);
        if (listedShare is null && standIn is not null)
        {
            // Review of the stand: the list read last stands in, and the symbol is not in it — listed since, perhaps. The pair
            // is not known to be absent: the service does not answer.
            throw new HistoryUnavailableException($"The instrument catalog did not answer, and the list read last has no {symbol}.", standIn);
        }

        return listedShare;
    }

    // The share of a symbol that is not a pair of the list read now: the set of shares read again (the share kept a minute
    // was looked up before the pairs); a set that fails gives the share of the set read before, or none.
    private async Task<Instrument?> Share(string symbol, Listed pairs, CancellationToken cancellation)
    {
        Listed? kept = _shares.Current;
        string[] symbols = [.. pairs.Instruments.Keys];
        try
        {
            Listed listed = await _shares.After(kept, () => Read("shares", symbol, token => catalog.Shares(symbols, token))).WaitAsync(cancellation);
            return listed.Instruments.GetValueOrDefault(symbol);
        }
        catch (HistoryUnavailableException)
        {
            return _shares.Current?.Instruments.GetValueOrDefault(symbol);
        }
    }

    // The journal tells once a minute that the list read last stands in for the catalog.
    private void Warn(HistoryUnavailableException exception, DateTimeOffset read)
    {
        DateTimeOffset now = time.GetUtcNow();
        lock (_warnedLock)
        {
            if (_warned is { } last && now - last < WarningEvery)
            {
                return;
            }

            _warned = now;
        }

        _logger?.LogWarning(exception, "The instrument catalog did not answer; the list read last, at {Read:O}, stands in for it. Not written again for a minute.", read);
    }

    // One list under the limit of the page; out of time or cut by the timeout of the client, the catalog did not answer —
    // the read has no request to cancel it.
    private async Task<Listed> Read(string step, string symbol, Func<CancellationToken, Task<IReadOnlyList<Instrument>>> list)
    {
        await Task.Yield();
        DateTimeOffset read = time.GetUtcNow();
        IReadOnlyList<Instrument> instruments;
        try
        {
            instruments = await _reads.Run(step, symbol, list, CancellationToken.None);
        }
        catch (ReadTimedOutException exception)
        {
            throw new HistoryUnavailableException($"The instrument catalog of the market-data service did not answer in {(long)PageReads.Limit.TotalSeconds} s.", exception, dropped: true);
        }
        catch (OperationCanceledException exception)
        {
            throw new HistoryUnavailableException("The instrument catalog of the market-data service did not answer in the time of its client.", exception, dropped: true);
        }

        return new Listed(read, instruments.GroupBy(instrument => instrument.Symbol, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal));
    }

    // The instruments of a list by symbol, and when they were read.
    private sealed record Listed(DateTimeOffset Read, IReadOnlyDictionary<string, Instrument> Instruments);

    // A failed read and when it failed.
    private sealed record Failed(DateTimeOffset At, ExceptionDispatchInfo Error);

    // One list read for all who wait for it: the one read since, the read under way, a new read — or the failure remembered.
    private sealed class SharedRead(TimeProvider time)
    {
        private readonly Lock _gate = new();
        private Failed? _failed;
        private volatile Listed? _listed;
        private Task<Listed>? _reading;

        public Listed? Current => _listed;

        public Task<Listed> After(Listed? seen, Func<Task<Listed>> read)
        {
            lock (_gate)
            {
                if (_listed is { } current && !ReferenceEquals(current, seen))
                {
                    return Task.FromResult(current);
                }

                if (_reading is { } reading)
                {
                    return reading;
                }

                if (_failed is { } failed && time.GetUtcNow() - failed.At < Remember)
                {
                    return Task.FromException<Listed>(failed.Error.SourceException);
                }

                // A read that has ended by now — the catalog answered before this line — has kept its list or its failure
                // under this very lock, which the same thread enters again: it is not the read under way, or it would stay
                // one for good. A read that ends later clears itself after this lock is left.
                Task<Listed> started = Run(read);
                if (!started.IsCompleted)
                {
                    _reading = started;
                }

                return started;
            }
        }

        // The read ends by clearing itself and keeping the list or the failure.
        private async Task<Listed> Run(Func<Task<Listed>> read)
        {
            try
            {
                Listed listed = await read();
                lock (_gate)
                {
                    _listed = listed;
                    _failed = null;
                    _reading = null;
                }

                return listed;
            }
            catch (Exception exception)
            {
                lock (_gate)
                {
                    _failed = new Failed(time.GetUtcNow(), ExceptionDispatchInfo.Capture(exception));
                    _reading = null;
                }

                throw;
            }
        }
    }
}
