using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using ProfitFox.Application.Commands.Trades.OpenTrade;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Integration.Application.Commands.Trades;

namespace ProfitFox.Tests.Integration.Application.Services.Trades;

/// <summary>
///     The handler of the messages of the exchange on the base: a fill that closes the trade while its close order is still
///     going ends that order in the same change. The trade used to stay «Закрывается» for good: the orders were changed while
///     they were enumerated, the change threw, and every read of the same fill threw again.
/// </summary>
[NonParallelizable]
public sealed class TradeEventHandlerTests
{
    private const string Worker = "trader-test";

    private TradeBench _bench = null!;
    private ITradeRepository _trades = null!;

    [SetUp]
    public async Task Start()
    {
        _bench = await TradeBench.Start();
        _trades = _bench.Services.GetRequiredService<ITradeRepository>();
    }

    [TearDown]
    public async Task Stop()
    {
        await _bench.DisposeAsync();
    }

    [TestCase(TradeOrderStatus.Pending, TradeOrderStatus.Cancelled)]
    [TestCase(TradeOrderStatus.Sent, TradeOrderStatus.Filled)]
    public async Task A_fill_that_closes_the_trade_before_its_close_order_ends_closes_it_and_ends_the_order(TradeOrderStatus going, TradeOrderStatus ended)
    {
        Trade trade = await Closing(going);
        TradeOrder close = await Close(trade.Id);
        var handler = new TradeEventHandler(_trades, TimeProvider.System, NullLogger.Instance);
        var fill = new ExchangeFill("e2", trade.Symbol, close.LinkId, TradeSide.Short, 238m, 0.4m, 0.05m, ExchangeFillType.Trade, ExchangeStopType.None, DateTimeOffset.UtcNow);

        await handler.HandleAsync(Worker, _bench.Main.Id, fill, MessageSource.Rest, await _trades.HoldingAsync(CancellationToken.None), CancellationToken.None);

        TradeBook book = (await _trades.ChangeAsync(trade.Id, null, _ => false, null, CancellationToken.None))!;
        Assert.That((book.Trade.State, book.Trade.CloseReason), Is.EqualTo((TradeState.Closed, (TradeCloseReason?)TradeCloseReason.Manual)));
        Assert.That((await Close(trade.Id)).Status, Is.EqualTo(ended));
    }

    // An open long of 0.4 SOLUSDT with its close by hand written and, for Sent, taken by the exchange.
    private async Task<Trade> Closing(TradeOrderStatus going)
    {
        Idea idea = await _bench.Idea(left: TimeSpan.FromMinutes(30));
        Trade trade = await _bench.Sender.Send(new OpenTradeCommand(idea.Id, null, null));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("e1", book.Trade.Id, TradeSide.Long, 237.40m, 0.4m, 0.05m, FillKind.Entry, null, now));
            book.Trade.Apply(book.Fills);
            book.Put(book.Orders.Single(order => order.Purpose == TradeOrderPurpose.Entry) with { Status = TradeOrderStatus.Filled });
            return TradeEventHandler.AddClose(book, TradeCloseReason.Manual, now);
        }, ["e1"], CancellationToken.None);
        if (going == TradeOrderStatus.Sent)
        {
            await _trades.ChangeAsync(trade.Id, null, book =>
            {
                book.Put(book.Orders.Single(order => order.Purpose == TradeOrderPurpose.Close) with { Status = TradeOrderStatus.Sent });
                return true;
            }, null, CancellationToken.None);
        }

        return trade;
    }

    private async Task<TradeOrder> Close(Guid id)
    {
        TradeBook book = (await _trades.ChangeAsync(id, null, _ => false, null, CancellationToken.None))!;
        return book.Orders.Single(order => order.Purpose == TradeOrderPurpose.Close);
    }
}
