using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Infrastructure.Clients.MarketData;
using ProfitFox.Tests.Integration.MarketData;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.MarketData;

/// <summary>
///     Change add-pair-order-book, task 1.3: the book now and the history of walls from the fake market-data service, which
///     answers in the shapes of the real one (read live on 2026-12-12): sizes of walls in coins, reach and spread as fractions,
///     bands in percents, a band past the reach of its side null.
/// </summary>
public sealed class RestOrderBookTests
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 12, 7, 0, 0, TimeSpan.Zero);

    // The book of SOLUSDT as the service gave it on 2026-12-12, shortened to two walls.
    private const string Collected =
        """
        {
          "time": "2026-12-12T06:56:28+00:00", "bid": 57.86, "ask": 57.87,
          "spread": 0.00017281603732826408, "buySlippage": 8.640801866413204e-05, "sellSlippage": 8.640801866413204e-05,
          "bidReach": 0.1739393415708978, "askReach": 0.17272962930959992,
          "bands": [
            { "percent": 0.25, "bid": 1451220.29, "ask": 1549775.394 },
            { "percent": 0.5, "bid": 6081303.642, "ask": 6435122.901 },
            { "percent": 1, "bid": 19408363.494, "ask": 18197907.839 },
            { "percent": 2, "bid": 32770336.308, "ask": 24842492.261 },
            { "percent": 5, "bid": 36463616.786, "ask": 35903701.107 }
          ],
          "wallThreshold": 784825.332615,
          "walls": [
            { "side": "ask", "price": 58.5, "startedAt": "2026-12-12T05:10:00+00:00", "endedAt": null, "end": null, "placed": 20000.5, "remaining": 18000.5, "filled": 1500, "cancelled": 500, "fills": 7 },
            { "side": "bid", "price": 57.42, "startedAt": "2026-12-12T06:53:25+00:00", "endedAt": null, "end": null, "placed": 37259.6, "remaining": 37259.3, "filled": 0, "cancelled": 0.3, "fills": 0 }
          ]
        }
        """;

    // A book of BTCUSDT whose 1000 levels end inside the band of 0.25 %: every band null, the reach told.
    private const string Short =
        """
        {
          "time": "2026-12-12T06:56:28+00:00", "bid": 100000.1, "ask": 100000.2, "spread": 1e-06, "buySlippage": 2e-06, "sellSlippage": null,
          "bidReach": 0.0021, "askReach": 0.0023,
          "bands": [
            { "percent": 0.25, "bid": null, "ask": null }, { "percent": 0.5, "bid": null, "ask": null }, { "percent": 1, "bid": null, "ask": null },
            { "percent": 2, "bid": null, "ask": null }, { "percent": 5, "bid": null, "ask": null }
          ],
          "wallThreshold": null, "walls": []
        }
        """;

    [Test]
    public async Task A_collected_book_is_read_with_its_bands_threshold_and_walls()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.OrderBooks["sol"] = Collected;
        IPairOrderBook book = new RestOrderBook(server.Http);

        OrderBookNow now = await book.Now("sol", CancellationToken.None);

        Assert.That(now.Time, Is.EqualTo(new DateTimeOffset(2026, 12, 12, 6, 56, 28, TimeSpan.Zero)));
        Assert.That((now.Bid, now.Ask, now.Mid), Is.EqualTo(((decimal?)57.86m, (decimal?)57.87m, (decimal?)57.865m)));
        Assert.That(now.Spread, Is.EqualTo(0.00017281603732826408m).Within(1e-12m));
        Assert.That(now.BuySlippage, Is.EqualTo(0.00008640801866413204m).Within(1e-12m));
        Assert.That(now.BidReach, Is.EqualTo(0.1739393415708978m).Within(1e-12m));
        Assert.That(now.Bands.Select(band => band.Percent), Is.EqualTo(new[] { 0.25m, 0.5m, 1m, 2m, 5m }));
        Assert.That(now.Bands[2], Is.EqualTo(new BookBand(1m, 19408363.494m, 18197907.839m)));
        Assert.That(now.WallThreshold, Is.EqualTo(784825.332615m));
        Assert.That(now.Walls, Is.EqualTo(new[]
        {
            new BookWall(BookSide.Ask, 58.5m, new DateTimeOffset(2026, 12, 12, 5, 10, 0, TimeSpan.Zero), null, null, 20000.5m, 18000.5m, 1500m, 500m, 7),
            new BookWall(BookSide.Bid, 57.42m, new DateTimeOffset(2026, 12, 12, 6, 53, 25, TimeSpan.Zero), null, null, 37259.6m, 37259.3m, 0m, 0.3m, 0)
        }));
        Assert.That(server.Data.RestQueries, Is.EqualTo(new[] { "/api/instruments/sol/order-book" }));
    }

    [Test]
    public async Task A_book_that_is_not_collected_has_no_time_no_values_no_bands_and_no_walls()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        IPairOrderBook book = new RestOrderBook(server.Http);

        OrderBookNow now = await book.Now("sol", CancellationToken.None);

        Assert.That((now.Time, now.Bid, now.Ask, now.Spread, now.WallThreshold), Is.EqualTo(((DateTimeOffset?)null, (decimal?)null, (decimal?)null, (decimal?)null, (decimal?)null)));
        Assert.That((now.Bands.Count, now.Walls.Count), Is.EqualTo((0, 0)));
    }

    [Test]
    public async Task A_band_past_the_reach_of_its_side_is_null_and_the_reach_is_told()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.OrderBooks["btc"] = Short;
        IPairOrderBook book = new RestOrderBook(server.Http);

        OrderBookNow now = await book.Now("btc", CancellationToken.None);

        Assert.That(now.Bands.Select(band => (band.Bid, band.Ask)), Is.All.EqualTo(((decimal?)null, (decimal?)null)));
        Assert.That((now.BidReach, now.AskReach, now.SellSlippage, now.WallThreshold), Is.EqualTo(((decimal?)0.0021m, (decimal?)0.0023m, (decimal?)null, (decimal?)null)));
        Assert.That(now.Spread, Is.EqualTo(0.000001m));
    }

    [TestCase(500)]
    [TestCase(502)]
    public async Task A_refusal_of_the_book_is_a_failure_of_the_service(int status)
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.OrderBookFailure = status;
        IPairOrderBook book = new RestOrderBook(server.Http);

        Assert.That(async () => await book.Now("sol", CancellationToken.None), Throws.TypeOf<HistoryUnavailableException>());
        Assert.That(async () => await book.Walls("sol", Now.AddHours(-1), Now, null, null, null, CancellationToken.None), Throws.TypeOf<HistoryUnavailableException>());
    }

    [Test]
    public async Task A_service_that_does_not_answer_is_a_failure_of_the_service()
    {
        await using MarketDataServer server = await MarketDataServer.Start(sockets: true);
        server.Data.Outage = FakeOutage.Reset;
        IPairOrderBook book = new RestOrderBook(server.Http);

        Assert.That(async () => await book.Now("sol", CancellationToken.None), Throws.TypeOf<HistoryUnavailableException>());
    }

    [Test]
    public async Task The_walls_of_a_window_come_the_latest_first_with_their_ends_and_next()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Time = new FakeTimeProvider(Now);
        server.Data.WallsPerPage = 2;
        server.Data.Walls["sol"] =
        [
            new FakeWall("ask", 241.5m, Now.AddHours(-3), Now.AddHours(-2), "cancelled", Placed: 8281.5m, Filled: 414.1m, Cancelled: 7867.4m, Fills: 3),
            new FakeWall("bid", 233m, Now.AddHours(-26), Placed: 14592.3m, Filled: 1287.6m, Fills: 12),
            new FakeWall("bid", 230m, Now.AddHours(-5), Now.AddHours(-4), "lost", Placed: 5000m),
            new FakeWall("ask", 250m, Now.AddMinutes(-30), Now.AddMinutes(-20), "outOfView", Placed: 4000m),
            new FakeWall("ask", 251m, Now.AddMinutes(-50), Now.AddMinutes(-40), "filled", Placed: 4000m, Filled: 4000m, Fills: 40)
        ];
        IPairOrderBook book = new RestOrderBook(server.Http);

        BookWallPage first = await book.Walls("sol", Now.AddDays(-2), Now, 1_000_000m, 300, null, CancellationToken.None);
        BookWallPage second = await book.Walls("sol", Now.AddDays(-2), Now, 1_000_000m, 300, first.Next, CancellationToken.None);
        BookWallPage third = await book.Walls("sol", Now.AddDays(-2), Now, 1_000_000m, 300, second.Next, CancellationToken.None);

        Assert.That(first.Walls.Select(wall => (wall.Price, wall.End)), Is.EqualTo(new[] { (250m, (WallEnd?)WallEnd.OutOfView), (251m, WallEnd.Filled) }));
        Assert.That(second.Walls.Select(wall => (wall.Price, wall.End)), Is.EqualTo(new[] { (241.5m, (WallEnd?)WallEnd.Cancelled), (230m, WallEnd.Lost) }));
        Assert.That(third.Walls.Single(), Is.EqualTo(new BookWall(BookSide.Bid, 233m, Now.AddHours(-26), null, null, 14592.3m, 13304.7m, 1287.6m, 0m, 12)));
        Assert.That((first.Next, third.Next), Is.EqualTo((FakeOrderBook.Cursor(Now.AddMinutes(-50), "ask", 251m), (string?)null)));
        Assert.That(second.Walls[0], Is.EqualTo(new BookWall(BookSide.Ask, 241.5m, Now.AddHours(-3), Now.AddHours(-2), WallEnd.Cancelled, 8281.5m, 0m, 414.1m, 7867.4m, 3)));
        string query = server.Data.RestQueries[1];
        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> asked = QueryHelpers.ParseQuery(query[query.IndexOf('?')..]);
        Assert.That(query, Does.StartWith("/api/instruments/sol/order-book/walls?"));
        Assert.That((asked["minTurnover"].ToString(), asked["minSeconds"].ToString(), asked["cursor"].ToString()), Is.EqualTo(("1000000", "300", first.Next)));
        Assert.That(DateTimeOffset.Parse(asked["from"]!, System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(Now.AddDays(-2)));
    }

    // Third review, finding L: the cursor after a wall is that of the service — the ticks of its start, its side and price.
    [Test]
    public void The_cursor_after_a_wall_is_that_of_the_service()
    {
        IPairOrderBook book = new RestOrderBook(new HttpClient());

        string cursor = book.CursorAfter(new BookWall(BookSide.Bid, 233.5m, Now, null, null, 1m, 1m, 0m, 0m, 0));

        Assert.That(cursor, Is.EqualTo(FakeOrderBook.Cursor(Now, "bid", 233.5m)));
    }

    [Test]
    public async Task Without_bounds_the_walls_are_asked_without_minTurnover_minSeconds_and_cursor()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        IPairOrderBook book = new RestOrderBook(server.Http);

        BookWallPage page = await book.Walls("sol", Now.AddHours(-1), Now, null, null, null, CancellationToken.None);

        Assert.That((page.Walls.Count, page.Next), Is.EqualTo((0, (string?)null)));
        Assert.That(server.Data.RestQueries.Single(), Does.Not.Contain("minTurnover").And.Not.Contain("minSeconds").And.Not.Contain("cursor"));
    }
}
