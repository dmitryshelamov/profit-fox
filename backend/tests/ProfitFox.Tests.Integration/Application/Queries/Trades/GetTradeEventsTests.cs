using ProfitFox.Application.Queries.Trades;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.Dapper.Repositories.Trades;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Integration.Application.Queries.Trades;

/// <summary>
///     Change add-trade-events, task 4.2 (design.md, decision 3): the feed of a trade read from the store is the feed of its
///     book, and a trade that is not there answers <see cref="KeyNotFoundException" />.
/// </summary>
[NonParallelizable]
public sealed class GetTradeEventsTests
{
    private ITradeRepository _trades = null!;

    [SetUp]
    public async Task Empty()
    {
        await BenchDatabase.Reset();
        _trades = BenchServices.Get<ITradeRepository>();
    }

    [Test]
    public async Task A_closed_trade_from_the_store_gives_the_feed_of_its_book()
    {
        ExchangeAccount account = await TradeStore.Account();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        Trade trade = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: now)))!;
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Put(book.Orders[0] with { Status = TradeOrderStatus.Sent, ExchangeOrderId = "b-1" });
            return true;
        }, null, CancellationToken.None);
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            TradeFill[] fills =
            [
                new TradeFill("e-1", trade.Id, TradeSide.Long, 237.40m, 0.4m, 0.05m, FillKind.Entry, null, now.AddSeconds(1)),
                new TradeFill("f-1", trade.Id, TradeSide.Long, 0m, 0m, 0.01m, FillKind.Funding, null, now.AddSeconds(2)),
                new TradeFill("s-1", trade.Id, TradeSide.Short, 239.00m, 0.4m, 0.05m, FillKind.Exit, TradeCloseReason.Stop, now.AddSeconds(3))
            ];
            book.Fills.AddRange(fills);
            book.Put(book.Orders[0] with { Status = TradeOrderStatus.Filled });
            book.Trade.Apply(book.Fills);
            return true;
        }, null, CancellationToken.None);

        TradeEventFeed feed = await BenchServices.Sender.Send(new GetTradeEventsQuery(trade.Id));

        TradeEventFeed expected = TradeEvents.Of((await _trades.BookAsync(trade.Id, CancellationToken.None))!);
        Assert.Multiple(() =>
        {
            Assert.That(feed.Events, Is.EqualTo(expected.Events));
            Assert.That((feed.Fees, feed.Funding), Is.EqualTo((0.10m, -0.01m)));
            Assert.That(feed.Events.Select(row => row.Kind), Is.EqualTo(new[]
            {
                TradeEventKind.Click, TradeEventKind.OrderWritten, TradeEventKind.OrderAccepted, TradeEventKind.Fill, TradeEventKind.Funding, TradeEventKind.Fill,
                TradeEventKind.Closed
            }));
        });
    }

    [Test]
    public void A_trade_that_is_not_there_is_not_found()
    {
        Assert.ThrowsAsync<KeyNotFoundException>(() => BenchServices.Sender.Send(new GetTradeEventsQuery(Guid.NewGuid())));
    }
}
