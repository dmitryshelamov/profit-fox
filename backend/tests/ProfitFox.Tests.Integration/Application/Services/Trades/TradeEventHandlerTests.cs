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

    // Change add-to-trade, spec idea-trades «Позиция выросла раньше исполнений добавки»: the position of 0.8 with an add of 0.4
    // sent and not filled is no error; once the fills of the add come, the trade holds 0.8 and the add is filled.
    [Test]
    public async Task A_position_grown_by_an_add_sent_before_its_fills_is_no_error()
    {
        Trade trade = await Adding(0.4m);
        TradeOrder add = await Add(trade.Id);
        var handler = new TradeEventHandler(_trades, TimeProvider.System, NullLogger.Instance);

        await handler.HandleAsync(Worker, _bench.Main.Id, Position(trade.Symbol, 0.8m), MessageSource.Stream, await _trades.HoldingAsync(CancellationToken.None), CancellationToken.None);
        Assert.That((await Book(trade.Id)).Trade.State, Is.EqualTo(TradeState.Open));

        var fill = new ExchangeFill("e2", trade.Symbol, add.LinkId, TradeSide.Long, 240m, 0.4m, 0.05m, ExchangeFillType.Trade, ExchangeStopType.None, DateTimeOffset.UtcNow);
        await handler.HandleAsync(Worker, _bench.Main.Id, fill, MessageSource.Stream, await _trades.HoldingAsync(CancellationToken.None), CancellationToken.None);

        TradeBook book = await Book(trade.Id);
        Assert.That((book.Trade.State, book.Trade.Numbers.Held, book.Trade.Numbers.EntryPrice), Is.EqualTo((TradeState.Open, 0.8m, (decimal?)238.70m)));
        Assert.That((await Add(trade.Id)).Status, Is.EqualTo(TradeOrderStatus.Filled));
    }

    // Spec idea-trades «Позиция выросла больше добавки».
    [Test]
    public async Task A_position_grown_by_more_than_the_add_sent_is_an_error()
    {
        Trade trade = await Adding(0.4m);
        var handler = new TradeEventHandler(_trades, TimeProvider.System, NullLogger.Instance);

        await handler.HandleAsync(Worker, _bench.Main.Id, Position(trade.Symbol, 1.2m), MessageSource.Stream, await _trades.HoldingAsync(CancellationToken.None), CancellationToken.None);

        Trade read = (await Book(trade.Id)).Trade;
        Assert.That((read.State, read.Reason), Is.EqualTo((TradeState.Error, (string?)"позиция на бирже больше сделки — 1.2 против 0.4")));
    }

    // Spec idea-trades «Позицию увеличили руками»: without an add the position bigger than the trade is an error as before.
    [Test]
    public async Task A_position_grown_by_hand_without_an_add_is_an_error()
    {
        Trade trade = await Adding(null);
        var handler = new TradeEventHandler(_trades, TimeProvider.System, NullLogger.Instance);

        await handler.HandleAsync(Worker, _bench.Main.Id, Position(trade.Symbol, 0.5m), MessageSource.Stream, await _trades.HoldingAsync(CancellationToken.None), CancellationToken.None);

        Trade read = (await Book(trade.Id)).Trade;
        Assert.That((read.State, read.Reason), Is.EqualTo((TradeState.Error, (string?)"позиция на бирже больше сделки — 0.5 против 0.4")));
    }

    // Review of the main session: Bybit told the add filled, then the position, and only then the fills of the add.
    [Test]
    public async Task A_position_grown_by_an_add_told_filled_before_its_fills_is_no_error()
    {
        Trade trade = await Adding(0.4m);
        TradeOrder add = await Add(trade.Id);
        var handler = new TradeEventHandler(_trades, TimeProvider.System, NullLogger.Instance);

        var told = new ExchangeOrderUpdate(trade.Symbol, add.LinkId, "order-add", ExchangeOrderState.Filled, 0.4m, null);
        await handler.HandleAsync(Worker, _bench.Main.Id, told, MessageSource.Stream, await _trades.HoldingAsync(CancellationToken.None), CancellationToken.None);
        await handler.HandleAsync(Worker, _bench.Main.Id, Position(trade.Symbol, 0.8m), MessageSource.Stream, await _trades.HoldingAsync(CancellationToken.None), CancellationToken.None);

        TradeBook book = await Book(trade.Id);
        Assert.That((book.Trade.State, (await Add(trade.Id)).Status, (await Add(trade.Id)).AddSettled), Is.EqualTo((TradeState.Open, TradeOrderStatus.Filled, false)));
    }

    // Review of the main session: a fill of an add is an entry, and never ends the order of the entry.
    [Test]
    public async Task A_fill_of_an_add_does_not_end_the_order_of_the_entry()
    {
        Idea idea = await _bench.Idea(left: TimeSpan.FromMinutes(30));
        Trade trade = await _bench.Sender.Send(new OpenTradeCommand(idea.Id, null, null));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("e1", book.Trade.Id, TradeSide.Long, 237.40m, 0.2m, 0.05m, FillKind.Entry, null, now));
            book.Trade.Apply(book.Fills);
            book.Put(book.Orders.Single(order => order.Purpose == TradeOrderPurpose.Entry) with { Status = TradeOrderStatus.Sent });
            book.Trade.AddOrdered(96m);
            book.Put(new TradeOrder(book.Trade.Id, book.NextNumber, TradeOrderPurpose.Add, null, 0.4m, TradeOrderStatus.Sent, 1, now, "order-add", null, now, Amount: 96m, ClickPrice: 240m, AddSettled: false));
            return true;
        }, ["e1"], CancellationToken.None);
        TradeOrder add = await Add(trade.Id);
        var handler = new TradeEventHandler(_trades, TimeProvider.System, NullLogger.Instance);

        var fill = new ExchangeFill("e2", trade.Symbol, add.LinkId, TradeSide.Long, 240m, 0.4m, 0.05m, ExchangeFillType.Trade, ExchangeStopType.None, DateTimeOffset.UtcNow);
        await handler.HandleAsync(Worker, _bench.Main.Id, fill, MessageSource.Stream, await _trades.HoldingAsync(CancellationToken.None), CancellationToken.None);

        TradeBook read = await Book(trade.Id);
        Assert.That(read.Orders.Single(order => order.Number == 1).Status, Is.EqualTo(TradeOrderStatus.Sent));
    }

    // Review of the main session: a trade closed by its fills gives up the add not sent yet and its sum.
    [Test]
    public async Task A_trade_closed_by_its_fills_cancels_its_add_not_sent_and_takes_its_sum_back()
    {
        Trade trade = await Adding(null);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Trade.AddOrdered(96m);
            book.Put(new TradeOrder(book.Trade.Id, book.NextNumber, TradeOrderPurpose.Add, null, 0.4m, TradeOrderStatus.Pending, 0, now, null, null, now, Amount: 96m, ClickPrice: 240m, AddSettled: false));
            return true;
        }, null, CancellationToken.None);
        var handler = new TradeEventHandler(_trades, TimeProvider.System, NullLogger.Instance);

        var stop = new ExchangeFill("x1", trade.Symbol, null, TradeSide.Short, 231.38m, 0.4m, 0.05m, ExchangeFillType.Trade, ExchangeStopType.StopLoss, DateTimeOffset.UtcNow);
        await handler.HandleAsync(Worker, _bench.Main.Id, stop, MessageSource.Stream, await _trades.HoldingAsync(CancellationToken.None), CancellationToken.None);

        TradeBook read = await Book(trade.Id);
        TradeOrder add = read.Orders.Single(order => order.Purpose == TradeOrderPurpose.Add);
        Assert.That((read.Trade.State, read.Trade.AddedAmount, add.Status, add.AddSettled), Is.EqualTo((TradeState.Closed, 0m, TradeOrderStatus.Cancelled, true)));
    }

    // An open long of 0.4 SOLUSDT entered at 237.40 and, with a quantity, an add of it sent and not filled.
    private async Task<Trade> Adding(decimal? quantity)
    {
        Idea idea = await _bench.Idea(left: TimeSpan.FromMinutes(30));
        Trade trade = await _bench.Sender.Send(new OpenTradeCommand(idea.Id, null, null));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("e1", book.Trade.Id, TradeSide.Long, 237.40m, 0.4m, 0.05m, FillKind.Entry, null, now));
            book.Trade.Apply(book.Fills);
            book.Put(book.Orders.Single(order => order.Purpose == TradeOrderPurpose.Entry) with { Status = TradeOrderStatus.Filled });
            if (quantity is { } size)
            {
                book.Trade.AddOrdered(96m);
                book.Put(new TradeOrder(book.Trade.Id, book.NextNumber, TradeOrderPurpose.Add, null, size, TradeOrderStatus.Sent, 1, now, "order-add", null, now, Amount: 96m, ClickPrice: 240m, AddSettled: false));
            }

            return true;
        }, ["e1"], CancellationToken.None);
        return trade;
    }

    private static ExchangePosition Position(string symbol, decimal size)
    {
        return new ExchangePosition(symbol, TradeSide.Long, size, 237.40m, 231.38m, 245.54m, 3m, true, 0m, 240m);
    }

    private async Task<TradeBook> Book(Guid id)
    {
        return (await _trades.ChangeAsync(id, null, _ => false, null, CancellationToken.None))!;
    }

    private async Task<TradeOrder> Add(Guid id)
    {
        return (await Book(id)).Orders.Single(order => order.Purpose == TradeOrderPurpose.Add);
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
