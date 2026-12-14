using ProfitFox.Domain.ValueObjects.Candidates;

namespace ProfitFox.Application.Ports.Exchange;

/// <summary>
///     A public trade of a pair: when the exchange made it, its price, quantity and id.
/// </summary>
public sealed record PublicTrade(string Symbol, DateTimeOffset At, decimal Price, decimal Quantity, string Id);

/// <summary>
///     The live pair of the pilot of candidates (change use-live-book-in-candidate-pilot, design.md, decision 1): the public
///     book (<c>orderbook.50</c>) and trades (<c>publicTrade</c>) of a linear USDT perpetual of the exchange by its socket, no
///     key. The book is kept in memory from the snapshot and the changes of the subscription; the trades and the state of the
///     connection go to the handlers, called on the threads of the stream.
/// </summary>
public interface ILivePairFeed
{
    /// <summary>
    ///     Subscribes to the book and the trades of the pair and returns once the exchange confirmed both.
    /// </summary>
    /// <exception cref="Exceptions.ExchangeException">The subscription was refused or did not open.</exception>
    Task<ILivePair> OpenAsync(string symbol, Action<PublicTrade> onTrade, Action<ExchangeStreamState> onState, CancellationToken cancellationToken);
}

/// <summary>
///     The subscription of a live pair; disposing of it closes it.
/// </summary>
public interface ILivePair : IAsyncDisposable
{
    string Symbol { get; }

    /// <summary>
    ///     Whether the book is synced since its last snapshot now.
    /// </summary>
    bool Synced { get; }

    /// <summary>
    ///     Whether the subscription of the book was closed for good — the package gave its connection up —, so it is opened
    ///     anew.
    /// </summary>
    bool Closed { get; }

    /// <summary>
    ///     The book with at most <paramref name="depth" /> levels a side, with the time of the exchange of its last change and
    ///     the moment it was read; null unless it is fit — synced since the last snapshot of the subscription, with no loss of
    ///     the connection and no break of the numbers of its updates since. How long ago it last changed does not matter.
    /// </summary>
    OrderBookSnapshot? Book(int depth);
}
