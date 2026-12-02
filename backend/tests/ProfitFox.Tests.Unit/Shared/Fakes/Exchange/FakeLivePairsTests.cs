using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Tests.Shared.Fakes.Exchange;

namespace ProfitFox.Tests.Unit.Shared.Fakes.Exchange;

/// <summary>
///     Change use-live-book-in-candidate-pilot, task 2.3: the fake live pair gives the book of an open subscription while it is
///     synced, sends the trades to the open subscriptions of the pair, drops and restores the connection and breaks the
///     numbers of the book on the word of the test, refuses a pair and records the subscriptions.
/// </summary>
public sealed class FakeLivePairsTests
{
    private static readonly DateTimeOffset Noon = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task An_open_pair_has_the_book_set_and_gets_the_trades()
    {
        var time = new FakeTimeProvider(Noon);
        FakeLivePairs feed = new FakeLivePairs(time).Set("BTCUSDT", 100, 100.02m);
        List<PublicTrade> trades = [];
        List<ExchangeStreamState> states = [];

        ILivePair pair = await feed.OpenAsync("BTCUSDT", trades.Add, states.Add, CancellationToken.None);
        time.Advance(TimeSpan.FromMinutes(5));
        feed.Trade("BTCUSDT", 100.01m);
        feed.Trade("ETHUSDT", 3000);

        OrderBookSnapshot book = pair.Book(1)!;
        Assert.That((book.Bids, book.Asks, book.ExchangeAt, book.ReceivedAt), Is.EqualTo((new[] { new BookLevel(100, 10) }, new[] { new BookLevel(100.02m, 10) }, Noon, Noon.AddMinutes(5))), "a quiet book stays fit");
        Assert.That(trades.Select(trade => (trade.Symbol, trade.Price, trade.At)), Is.EqualTo(new[] { ("BTCUSDT", 100.01m, Noon.AddMinutes(5)) }));
        Assert.That((feed.Open, feed.Opened), Is.EqualTo((new[] { "BTCUSDT" }, new[] { ("BTCUSDT", Noon) })));

        await pair.DisposeAsync();
        Assert.That((feed.Open, feed.Closed, pair.Book(25)), Is.EqualTo((Array.Empty<string>(), new[] { ("BTCUSDT", Noon.AddMinutes(5)) }, (OrderBookSnapshot?)null)));
    }

    [Test]
    public async Task A_dropped_or_broken_pair_has_no_book_until_it_is_back()
    {
        var time = new FakeTimeProvider(Noon);
        FakeLivePairs feed = new FakeLivePairs(time).Set("BTCUSDT", 100, 100.02m);
        List<PublicTrade> trades = [];
        List<ExchangeStreamState> states = [];
        ILivePair pair = await feed.OpenAsync("BTCUSDT", trades.Add, states.Add, CancellationToken.None);

        feed.Drop("BTCUSDT");
        feed.Trade("BTCUSDT", 99);
        Assert.That((pair.Book(25), trades.Count), Is.EqualTo(((OrderBookSnapshot?)null, 0)), "no book and no trade while the connection is lost");
        feed.Restore("BTCUSDT");
        Assert.That(pair.Book(25), Is.Not.Null);

        feed.Unsync("BTCUSDT");
        Assert.That(pair.Book(25), Is.Null, "a break of the numbers");
        feed.Resync("BTCUSDT");
        Assert.That(pair.Book(25), Is.Not.Null);
        Assert.That(states, Is.EqualTo(new[] { ExchangeStreamState.Lost, ExchangeStreamState.Restored }));

        feed.Clear("BTCUSDT");
        Assert.That(pair.Book(25), Is.Null, "no snapshot yet");
    }

    [Test]
    public void A_refused_pair_does_not_open()
    {
        var feed = new FakeLivePairs(TimeProvider.System);
        feed.Refused.Add("BTCUSDT");

        Assert.ThrowsAsync<ExchangeException>(() => feed.OpenAsync("BTCUSDT", _ => { }, _ => { }, CancellationToken.None));
        Assert.That(feed.Opened, Is.Empty);
    }
}
