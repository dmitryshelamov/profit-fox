using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.ValueObjects.Candidates;

namespace ProfitFox.Tests.Shared.Fakes.Exchange;

/// <summary>
///     The public socket of Bybit in memory for the pilot of candidates (change use-live-book-in-candidate-pilot, task 2.3),
///     plugged into <see cref="ILivePairFeed" />, not into a socket. The test sets the book of a pair, sends its trades, drops
///     the connection, breaks the numbers of the book without dropping it and brings the pair back with a new snapshot; the
///     book of an open subscription is fit only while it is synced; the test can also close the book of a pair for good and
///     hold the opening of a pair. Every subscription opened and closed is recorded, and a pair the test refuses does not
///     open. The trades go to the handlers at once, on the thread of the test.
/// </summary>
public sealed class FakeLivePairs(TimeProvider time) : ILivePairFeed
{
    private readonly Lock _gate = new Lock();
    private readonly Dictionary<string, (IReadOnlyList<BookLevel> Bids, IReadOnlyList<BookLevel> Asks, DateTimeOffset At)> _books = new Dictionary<string, (IReadOnlyList<BookLevel> Bids, IReadOnlyList<BookLevel> Asks, DateTimeOffset At)>(StringComparer.Ordinal);
    private readonly List<Pair> _open = [];

    /// <summary>
    ///     Every subscription opened, with the moment.
    /// </summary>
    public List<(string Symbol, DateTimeOffset At)> Opened { get; } = [];

    /// <summary>
    ///     Every subscription closed, with the moment.
    /// </summary>
    public List<(string Symbol, DateTimeOffset At)> Closed { get; } = [];

    /// <summary>
    ///     The pairs the exchange refuses to subscribe to.
    /// </summary>
    public HashSet<string> Refused { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    ///     How many times a book was read.
    /// </summary>
    public int Reads { get; private set; }

    /// <summary>
    ///     The pairs with an open subscription.
    /// </summary>
    public IReadOnlyList<string> Open
    {
        get
        {
            lock (_gate)
            {
                return [.. _open.Select(pair => pair.Symbol).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            }
        }
    }

    /// <summary>
    ///     The book of the pair: two levels a side at the prices with <paramref name="size" /> each, changed by the exchange now.
    /// </summary>
    public FakeLivePairs Set(string symbol, decimal bid, decimal ask, decimal size = 10, DateTimeOffset? at = null)
    {
        return Set(symbol, [new BookLevel(bid, size), new BookLevel(bid - 0.05m, size)], [new BookLevel(ask, size), new BookLevel(ask + 0.05m, size)], at);
    }

    /// <summary>
    ///     The book of the pair as the exchange changed it at <paramref name="at" />, now by default.
    /// </summary>
    public FakeLivePairs Set(string symbol, IReadOnlyList<BookLevel> bids, IReadOnlyList<BookLevel> asks, DateTimeOffset? at = null)
    {
        lock (_gate)
        {
            _books[symbol] = (bids, asks, at ?? time.GetUtcNow());
        }

        return this;
    }

    /// <summary>
    ///     The pairs whose subscription opens only once the test sets their gate.
    /// </summary>
    public Dictionary<string, TaskCompletionSource> Gates { get; } = new Dictionary<string, TaskCompletionSource>(StringComparer.Ordinal);

    /// <summary>
    ///     The exchange has no book of the pair: a subscription waits for its snapshot.
    /// </summary>
    public void Clear(string symbol)
    {
        lock (_gate)
        {
            _books.Remove(symbol);
        }
    }

    /// <summary>
    ///     A public trade of the pair at <paramref name="at" />, now by default, sent to every open subscription of the pair
    ///     whose connection is alive.
    /// </summary>
    public void Trade(string symbol, decimal price, DateTimeOffset? at = null, decimal quantity = 1)
    {
        List<Pair> pairs;
        lock (_gate)
        {
            pairs = [.. _open.Where(pair => pair.Symbol == symbol && pair.Connected)];
        }

        var trade = new PublicTrade(symbol, at ?? time.GetUtcNow(), price, quantity, Guid.NewGuid().ToString("N"));
        foreach (Pair pair in pairs)
        {
            pair.OnTrade(trade);
        }
    }

    /// <summary>
    ///     The connection of the pair is lost: no trade comes and the book is not fit until <see cref="Restore" />.
    /// </summary>
    public void Drop(string symbol)
    {
        foreach (Pair pair in Pairs(symbol))
        {
            pair.Connected = false;
            pair.Synced = false;
            pair.OnState(ExchangeStreamState.Lost);
        }
    }

    /// <summary>
    ///     The connection of the pair is back with a new snapshot of the book.
    /// </summary>
    public void Restore(string symbol)
    {
        foreach (Pair pair in Pairs(symbol))
        {
            pair.Connected = true;
            pair.Synced = true;
            pair.OnState(ExchangeStreamState.Restored);
        }
    }

    /// <summary>
    ///     An update of the book broke its numbers: the connection lives, the book is not fit until <see cref="Resync" />.
    /// </summary>
    public void Unsync(string symbol)
    {
        foreach (Pair pair in Pairs(symbol))
        {
            pair.Synced = false;
        }
    }

    /// <summary>
    ///     The exchange closed the subscription of the book of the pair for good.
    /// </summary>
    public void Break(string symbol)
    {
        foreach (Pair pair in Pairs(symbol))
        {
            pair.Closed = true;
        }
    }

    /// <summary>
    ///     A new snapshot of the book came.
    /// </summary>
    public void Resync(string symbol)
    {
        foreach (Pair pair in Pairs(symbol))
        {
            pair.Synced = true;
        }
    }

    public async Task<ILivePair> OpenAsync(string symbol, Action<PublicTrade> onTrade, Action<ExchangeStreamState> onState, CancellationToken cancellationToken)
    {
        TaskCompletionSource? gate;
        lock (_gate)
        {
            gate = Gates.GetValueOrDefault(symbol);
        }

        if (gate is not null)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        lock (_gate)
        {
            if (Refused.Contains(symbol))
            {
                throw new ExchangeException($"Bybit не открыл стакан и сделки {symbol}");
            }

            var pair = new Pair(this, symbol, onTrade, onState);
            _open.Add(pair);
            Opened.Add((symbol, time.GetUtcNow()));
            return pair;
        }
    }

    private List<Pair> Pairs(string symbol)
    {
        lock (_gate)
        {
            return [.. _open.Where(pair => pair.Symbol == symbol)];
        }
    }

    private OrderBookSnapshot? BookOf(Pair pair, int depth)
    {
        lock (_gate)
        {
            Reads++;
            if (!_open.Contains(pair) || !pair.Connected || !pair.KeptSynced || pair.Closed || !_books.TryGetValue(pair.Symbol, out (IReadOnlyList<BookLevel> Bids, IReadOnlyList<BookLevel> Asks, DateTimeOffset At) book))
            {
                return null;
            }

            return new OrderBookSnapshot(pair.Symbol, [.. book.Bids.Take(depth)], [.. book.Asks.Take(depth)], book.At, time.GetUtcNow());
        }
    }

    private void Close(Pair pair)
    {
        lock (_gate)
        {
            if (_open.Remove(pair))
            {
                Closed.Add((pair.Symbol, time.GetUtcNow()));
            }
        }
    }

    private bool HasBook(string symbol)
    {
        lock (_gate)
        {
            return _books.ContainsKey(symbol);
        }
    }

    private sealed class Pair(FakeLivePairs feed, string symbol, Action<PublicTrade> onTrade, Action<ExchangeStreamState> onState) : ILivePair
    {
        private bool _synced = true;

        public string Symbol { get; } = symbol;

        public bool Connected { get; set; } = true;

        public bool Synced
        {
            get => _synced && Connected && !Closed && feed.HasBook(Symbol);
            set => _synced = value;
        }

        public bool Closed { get; set; }

        /// <summary>
        ///     Synced as the test left it, whatever the connection and the book.
        /// </summary>
        public bool KeptSynced => _synced;

        public Action<PublicTrade> OnTrade { get; } = onTrade;

        public Action<ExchangeStreamState> OnState { get; } = onState;

        public OrderBookSnapshot? Book(int depth)
        {
            return feed.BookOf(this, depth);
        }

        public ValueTask DisposeAsync()
        {
            feed.Close(this);
            return ValueTask.CompletedTask;
        }
    }
}
