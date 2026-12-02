using System.Net;

using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Infrastructure.Clients.Bybit;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.Bybit;

/// <summary>
///     Change add-idea-candidate-shadow, task 2.2 (design.md, decision 3): the public book of a pair from
///     <c>/v5/market/orderbook</c> of the category <c>linear</c> with the asked depth, without a key, with the time of the
///     exchange; a refusal for the limit of requests is for now.
/// </summary>
public sealed class BybitOrderBookClientTests
{
    private const string Book =
        """{"retCode":0,"retMsg":"OK","result":{"s":"BTCUSDT","b":[["96000.5","1.2"],["96000.1","3"]],"a":[["96001","0.5"],["96002.5","4.25"]],"ts":1795881600123,"u":230704,"seq":1432604333,"cts":1795881600100},"retExtInfo":{},"time":1795881600200}""";

    private StubHttpHandler _bybit = null!;

    [SetUp]
    public void Stub()
    {
        _bybit = new StubHttpHandler();
    }

    [TearDown]
    public void Drop()
    {
        _bybit.Dispose();
    }

    [Test]
    public async Task The_book_has_both_sides_from_the_best_and_the_time_of_the_exchange()
    {
        _bybit.Json(Book);
        var time = new FakeTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(1795881600300));

        OrderBookSnapshot? book = await new BybitOrderBookClient(_bybit.Client(), new BybitSettings(), time).OrderBookAsync("BTCUSDT", 25, CancellationToken.None);

        Assert.That(book!.Bids, Is.EqualTo(new[] { new BookLevel(96000.5m, 1.2m), new BookLevel(96000.1m, 3m) }));
        Assert.That(book.Asks, Is.EqualTo(new[] { new BookLevel(96001m, 0.5m), new BookLevel(96002.5m, 4.25m) }));
        Assert.That((book.ExchangeAt, book.RequestedAt, book.ReceivedAt, book.ServerAt), Is.EqualTo((DateTimeOffset.FromUnixTimeMilliseconds(1795881600123), time.GetUtcNow(), time.GetUtcNow(), (DateTimeOffset?)DateTimeOffset.FromUnixTimeMilliseconds(1795881600200))));
        Assert.That(book.Age, Is.EqualTo(TimeSpan.FromMilliseconds(77)), "on the clock of Bybit");
        Uri uri = _bybit.Requests.Single().Uri;
        Assert.That(uri.AbsolutePath, Is.EqualTo("/v5/market/orderbook"));
        Assert.That(uri.Query, Does.Contain("category=linear").And.Contain("symbol=BTCUSDT").And.Contain("limit=25"));
        Assert.That(_bybit.Requests.Single().Headers.Keys, Does.Not.Contain("X-BAPI-API-KEY"));
    }

    [Test]
    public void A_refusal_for_the_limit_of_requests_is_for_now()
    {
        _bybit.Status(HttpStatusCode.TooManyRequests);

        Assert.ThrowsAsync<ExchangeUnavailableException>(() => new BybitOrderBookClient(_bybit.Client(), new BybitSettings(), TimeProvider.System).OrderBookAsync("BTCUSDT", 25, CancellationToken.None));
    }
}
