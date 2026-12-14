using System.Collections.Concurrent;

using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Infrastructure.Clients.Bybit;
using ProfitFox.Tests.Integration.Exchange;
using ProfitFox.Tests.Integration.Worker;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.Bybit;

/// <summary>
///     Change use-live-book-in-candidate-pilot, task 2.2 (spec «Годность живой книги», «Разрыв подписки»): the live pair on
///     <c>Bybit.Net</c> against a fake public socket — the book from its snapshot and its changes, a change before the
///     snapshot not applied, a break of the numbers of the updates and a reconnection leave no book until a new snapshot, the
///     trades of the pair go to the handler and the events of the connection are told. No key.
/// </summary>
[NonParallelizable]
public sealed class BybitLivePairFeedTests
{
    private const string Book = "orderbook.50.BTCUSDT";
    private const string Trades = "publicTrade.BTCUSDT";
    private static readonly DateTimeOffset Noon = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private FakeBybitSocket _bybit = null!;
    private BybitPublicSocket _socket = null!;

    [SetUp]
    public async Task Start()
    {
        _bybit = await FakeBybitSocket.Start();
        _socket = new BybitPublicSocket(new BybitSettings(SocketAddress: _bybit.Address), TimeSpan.FromMilliseconds(200));
    }

    [TearDown]
    public async Task Stop()
    {
        _socket.Dispose();
        await _bybit.DisposeAsync();
    }

    [Test]
    public async Task The_book_is_its_snapshot_with_the_later_changes_and_the_trades_come_to_the_handler()
    {
        var trades = new ConcurrentQueue<PublicTrade>();
        Task<ILivePair> opening = new BybitLivePairFeed(_socket, TimeProvider.System).OpenAsync("BTCUSDT", trades.Enqueue, _ => { }, CancellationToken.None);
        await Poll.Until("the book and the trades are subscribed", () => Task.FromResult(_bybit.Subscribed(Book) && _bybit.Subscribed(Trades)));

        await _bybit.Send(FakeBybitSocket.Delta("BTCUSDT", 5, Noon, [(99.99m, 7)], []));
        await _bybit.Send(FakeBybitSocket.Snapshot("BTCUSDT", 10, Noon.AddSeconds(1), [(100.00m, 1), (99.98m, 2)], [(100.02m, 3), (100.04m, 4)]));
        await using ILivePair pair = await opening;
        await _bybit.Send(FakeBybitSocket.Delta("BTCUSDT", 11, Noon.AddSeconds(2), [(99.98m, 0), (99.97m, 5)], [(100.03m, 6)]));
        await _bybit.Send(FakeBybitSocket.Trade("BTCUSDT", 100.02m, 0.5m, Noon.AddSeconds(3), "t-1"));

        await Poll.Until("the change is applied", () => Task.FromResult(pair.Book(25)?.Asks.Count == 3));
        OrderBookSnapshot book = pair.Book(25)!;
        Assert.That(book.Bids, Is.EqualTo(new[] { new BookLevel(100.00m, 1), new BookLevel(99.97m, 5) }), "99.99 came before the snapshot, 99.98 is removed");
        Assert.That(book.Asks, Is.EqualTo(new[] { new BookLevel(100.02m, 3), new BookLevel(100.03m, 6), new BookLevel(100.04m, 4) }));
        Assert.That(book.ExchangeAt, Is.EqualTo(Noon.AddSeconds(2)));
        Assert.That(pair.Book(1)!.Asks, Is.EqualTo(new[] { new BookLevel(100.02m, 3) }));
        await Poll.Until("the trade comes", () => Task.FromResult(!trades.IsEmpty));
        Assert.That(trades.Single(), Is.EqualTo(new PublicTrade("BTCUSDT", Noon.AddSeconds(3), 100.02m, 0.5m, "t-1")));
        Assert.That(_bybit.Received, Has.None.Contains("api_key").And.None.Contains("auth"), "no key");
    }

    [Test]
    public async Task A_break_of_the_numbers_leaves_no_book_until_a_new_snapshot()
    {
        _bybit.OnSubscribe = topic => topic == Book ? FakeBybitSocket.Snapshot("BTCUSDT", 10, Noon, [(100.00m, 1)], [(100.02m, 1)]) : null;
        await using ILivePair pair = await new BybitLivePairFeed(_socket, TimeProvider.System).OpenAsync("BTCUSDT", _ => { }, _ => { }, CancellationToken.None);
        Assert.That(pair.Book(25)!.BestBid, Is.EqualTo(100.00m));

        _bybit.OnSubscribe = null;
        await _bybit.Send(FakeBybitSocket.Delta("BTCUSDT", 12, Noon.AddSeconds(1), [(99.00m, 1)], []));

        await Poll.Until("the book is not fit after the break", () => Task.FromResult(pair.Book(25) is null));
        await Poll.Until("the book is subscribed again", () => Task.FromResult(_bybit.Subscribed(Book)));
        await _bybit.Send(FakeBybitSocket.Snapshot("BTCUSDT", 20, Noon.AddSeconds(2), [(101.00m, 2)], [(101.02m, 2)]));
        await Poll.Until("the new snapshot makes it fit", () => Task.FromResult(pair.Book(25)?.BestBid == 101.00m));
        Assert.That(pair.Book(25)!.Bids, Is.EqualTo(new[] { new BookLevel(101.00m, 2) }), "nothing of the book before the break");
    }

    [Test]
    public async Task A_lost_connection_leaves_no_book_until_the_snapshot_after_the_reconnection()
    {
        var states = new ConcurrentQueue<ExchangeStreamState>();
        _bybit.OnSubscribe = topic => topic == Book ? FakeBybitSocket.Snapshot("BTCUSDT", 10, Noon, [(100.00m, 1)], [(100.02m, 1)]) : null;
        await using ILivePair pair = await new BybitLivePairFeed(_socket, TimeProvider.System).OpenAsync("BTCUSDT", _ => { }, states.Enqueue, CancellationToken.None);
        int accepted = _bybit.Accepted;
        _bybit.OnSubscribe = null;

        _bybit.Drop();

        await Poll.Until("the loss is told", () => Task.FromResult(states.Contains(ExchangeStreamState.Lost)));
        Assert.That((pair.Book(25), pair.Synced, pair.Closed), Is.EqualTo(((OrderBookSnapshot?)null, false, false)), "not synced, not given up");
        await Poll.Until("the client comes back and subscribes again", () => Task.FromResult(_bybit.Accepted > accepted && _bybit.Subscribed(Book) && _bybit.Subscribed(Trades)));
        await Poll.Until("the return is told", () => Task.FromResult(states.Contains(ExchangeStreamState.Restored)));
        Assert.That(pair.Book(25), Is.Null, "no snapshot after the reconnection yet");
        await _bybit.Send(FakeBybitSocket.Snapshot("BTCUSDT", 1, Noon.AddMinutes(1), [(100.50m, 1)], [(100.52m, 1)]));
        await Poll.Until("the new snapshot makes it fit", () => Task.FromResult(pair.Book(25)?.BestBid == 100.50m));
        Assert.That((pair.Synced, pair.Closed), Is.EqualTo((true, false)));
    }

    [Test]
    public async Task A_closed_pair_unsubscribes_and_leaves_the_client_of_the_process_open()
    {
        _bybit.OnSubscribe = topic => topic.StartsWith("orderbook.", StringComparison.Ordinal) ? FakeBybitSocket.Snapshot(topic["orderbook.50.".Length..], 10, Noon, [(100.00m, 1)], [(100.02m, 1)]) : null;
        var feed = new BybitLivePairFeed(_socket, TimeProvider.System);
        ILivePair btc = await feed.OpenAsync("BTCUSDT", _ => { }, _ => { }, CancellationToken.None);
        await using ILivePair eth = await feed.OpenAsync("ETHUSDT", _ => { }, _ => { }, CancellationToken.None);

        await btc.DisposeAsync();

        await Poll.Until("the pair is unsubscribed", () => Task.FromResult(!_bybit.Subscribed(Book) && !_bybit.Subscribed(Trades)));
        Assert.That((_bybit.Subscribed("orderbook.50.ETHUSDT"), eth.Book(25) is not null), Is.EqualTo((true, true)));
    }
}
