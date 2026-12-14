using Bybit.Net.Enums;
using Bybit.Net.Objects.Models.V5;
using Bybit.Net.SymbolOrderBooks;

using CryptoExchange.Net.Interfaces;
using CryptoExchange.Net.Objects;
using CryptoExchange.Net.Objects.Sockets;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.ValueObjects.Candidates;

namespace ProfitFox.Infrastructure.Clients.Bybit;

/// <summary>
///     The live pair of the pilot of candidates on the public socket of Bybit (change use-live-book-in-candidate-pilot,
///     design.md, decision 1): <see cref="BybitSymbolOrderBook" /> of the category <c>linear</c> at the depth of 50 —
///     <c>orderbook.50.{pair}</c>, the book from its snapshot and its changes, rebuilt by the package after a break of the
///     numbers of the updates, a new snapshot or a reconnection — and <c>publicTrade.{pair}</c>, both on the
///     <see cref="BybitPublicSocket" /> of the process. The book is fit only while the package says it is synced; how long ago
///     it last changed does not matter. No key.
/// </summary>
internal sealed class BybitLivePairFeed(BybitPublicSocket socket, TimeProvider time, ILogger<BybitLivePairFeed>? logger = null) : ILivePairFeed
{
    /// <summary>
    ///     The levels a side of the subscription of the book.
    /// </summary>
    public const int Depth = 50;

    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    /// <summary>
    ///     The trade of a message of <c>publicTrade</c>.
    /// </summary>
    public static PublicTrade Trade(BybitTrade trade)
    {
        return new PublicTrade(trade.Symbol, new DateTimeOffset(DateTime.SpecifyKind(trade.Timestamp, DateTimeKind.Utc)), trade.Price, trade.Quantity, trade.TradeId);
    }

    public async Task<ILivePair> OpenAsync(string symbol, Action<PublicTrade> onTrade, Action<ExchangeStreamState> onState, CancellationToken cancellationToken)
    {
        var book = new BybitSymbolOrderBook(symbol, Category.Linear, options => options.Limit = Depth, NullLoggerFactory.Instance, socket.Client);
        var pair = new Pair(symbol, book, onState, time);
        try
        {
            WebSocketResult<UpdateSubscription> trades = await socket.Client.V5LinearApi.SubscribeToTradeUpdatesAsync(
                symbol,
                update =>
                {
                    foreach (BybitTrade trade in update.Data)
                    {
                        onTrade(Trade(trade));
                    }
                },
                cancellationToken);
            if (!trades.Success)
            {
                throw new ExchangeException($"Bybit не открыл ленту сделок {symbol}: {trades.Error?.Message}");
            }

            pair.Add(trades.Data!);
            CallResult started = await book.StartAsync(cancellationToken);
            if (!started.Success)
            {
                throw new ExchangeException($"Bybit не открыл стакан {symbol}: {started.Error?.Message}");
            }

            return pair;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "The live pair {Symbol} did not open.", symbol);
            await pair.DisposeAsync();
            throw;
        }
    }

    private sealed class Pair : ILivePair
    {
        private readonly BybitSymbolOrderBook _book;
        private readonly BybitStreamSubscription _trades;
        private readonly TimeProvider _time;

        public Pair(string symbol, BybitSymbolOrderBook book, Action<ExchangeStreamState> onState, TimeProvider time)
        {
            Symbol = symbol;
            _book = book;
            _time = time;
            _trades = new BybitStreamSubscription(new Nothing(), onState);
        }

        public string Symbol { get; }

        public bool Synced => _book.Status == OrderBookStatus.Synced;

        public bool Closed => _book.Status is OrderBookStatus.Disconnected or OrderBookStatus.Disposing or OrderBookStatus.Disposed;

        public void Add(UpdateSubscription subscription)
        {
            _trades.Add(subscription);
        }

        public OrderBookSnapshot? Book(int depth)
        {
            if (_book.Status != OrderBookStatus.Synced)
            {
                return null;
            }

            (ISymbolOrderBookEntry[] bids, ISymbolOrderBookEntry[] asks) = _book.Book;
            var at = new DateTimeOffset(DateTime.SpecifyKind(_book.UpdateServerTime ?? _book.UpdateTime, DateTimeKind.Utc));

            // The levels and the status are read apart: a book that lost its sync in between is not given.
            return _book.Status != OrderBookStatus.Synced
                ? null
                : new OrderBookSnapshot(
                    Symbol,
                    [.. bids.Take(depth).Select(level => new BookLevel(level.Price, level.Quantity))],
                    [.. asks.Take(depth).Select(level => new BookLevel(level.Price, level.Quantity))],
                    at,
                    _time.GetUtcNow());
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await _book.StopAsync();
            }
            catch (Exception)
            {
                // A book that never started has nothing to stop.
            }

            _book.Dispose();
            await _trades.DisposeAsync();
        }
    }

    // The client is the process's: closing a pair leaves it open.
    private sealed class Nothing : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
