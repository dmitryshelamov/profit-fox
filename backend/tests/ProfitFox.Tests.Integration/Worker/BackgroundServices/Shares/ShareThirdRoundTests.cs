using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.Dapper.Repositories.Trades;
using ProfitFox.Tests.Shared.Fakes.Exchange;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Shares;

/// <summary>
///     Change take-moex-idea-trades, the third round of the review: a stop order at the broker is taken for a row only when no
///     row of any trade of the account holds it and it was placed after the row was first tried; an entry the exchange ended
///     short is final and is not read every second, and a pause of its read does not stop the trade; a repeat of a stop
///     order told a duplicate with nothing found gets a new key; the entry is completed only by what its order executed.
/// </summary>
[NonParallelizable]
public sealed class ShareThirdRoundTests
{
    // Finding A: the stop order of trade B is held by B's row; the settle of an old trade A on the same share does not take it.
    [Test]
    public async Task The_settle_of_an_old_trade_does_not_cancel_the_stop_of_a_new_trade_on_the_same_share()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade b = await bench.Open(TradeSide.Short, target: null);
        BrokerStopOrder stop = bench.Broker.Stops(true).Single();
        DateTimeOffset tried = bench.Time.GetUtcNow().AddMinutes(-10);
        Trade a = TradeGenerator.Share(bench.Account.Id, symbol: "SBER-OLD", side: TradeSide.Short, created: tried.AddMinutes(-1), stop: stop.StopPrice);
        await TradeStore.Open(a);
        await ShareTraderBench.Trades.ChangeAsync(a.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("ti:old:t1", a.Id, TradeSide.Short, 306.70m, 30m, 0m, FillKind.Entry, null, tried));
            book.Fills.Add(new TradeFill("ti:old:t2", a.Id, TradeSide.Long, 300.00m, 30m, 0m, FillKind.Exit, TradeCloseReason.Exchange, tried.AddMinutes(1)));
            book.Trade.Apply(book.Fills);
            book.Put(new TradeOrder(a.Id, 2, TradeOrderPurpose.Stop, TradeCloseReason.Stop, 30m, TradeOrderStatus.Pending, 1, tried.AddSeconds(2), null, "исход заявки неизвестен", tried, stop.StopPrice, RequestId: Guid.NewGuid()));
            return true;
        }, null, CancellationToken.None);

        await bench.Pass(2);

        Assert.That(bench.Broker.Stops(true).Select(order => order.StopOrderId), Is.EqualTo(new[] { stop.StopOrderId }), "the stop of B stays");
        Assert.That((await ShareTraderBench.Book(a.Id)).Orders.Single(order => order.Number == 2).Status, Is.EqualTo(TradeOrderStatus.Cancelled));
        Assert.That((await ShareTraderBench.Book(b.Id)).Orders.Single(order => order.Purpose == TradeOrderPurpose.Stop).Status, Is.EqualTo(TradeOrderStatus.Sent));
    }

    // Finding A: a stop order the owner placed by hand before the row was tried is not taken for it — five minutes before,
    // past the minute the clock of the broker may be apart (fourth round, finding 2).
    [Test]
    public async Task A_stop_the_owner_placed_before_the_row_was_tried_is_not_taken_for_it()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        string hand = bench.Broker.PlaceByHand(ShareTraderBench.BrokerAccount, new BrokerStopOrderRequest(ShareTraderBench.Uid, BrokerStopKind.StopLoss, TradeSide.Short, 3, 298.00m, Guid.NewGuid(), false));
        bench.Time.Advance(TimeSpan.FromMinutes(5));
        bench.Broker.StopAnswers.Enqueue(new ExchangeAnswer(ExchangeAnswerKind.Temporary, ShareBrokerCodes.Unknown, "нет ответа"));
        Trade trade = await bench.Pending(target: null);

        await bench.Pass(2);
        await bench.After(TimeSpan.FromSeconds(5), 2);

        TradeOrder row = (await ShareTraderBench.Book(trade.Id)).Orders.Single(order => order.Purpose == TradeOrderPurpose.Stop);
        Assert.That(row.Status, Is.EqualTo(TradeOrderStatus.Sent));
        Assert.That(row.ExchangeOrderId, Is.Not.EqualTo(hand), "the stop of the owner is not the trade's");
    }

    // Finding B: the exchange ended the entry with 2 lots of 3: the short quantity is final and the order is not read again
    // and again.
    [Test]
    public async Task An_entry_ended_short_by_the_exchange_is_final_and_is_not_read_every_pass()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.FillAtOnce = false;
        Trade trade = await bench.Pending(target: null);
        await bench.Pass();
        Guid request = bench.Broker.Orders().Single().RequestId;
        bench.Broker.FillOrder(request, 306.70m, 2);
        bench.Broker.EndOrder(request);
        await bench.Pass();

        await bench.After(TimeSpan.FromSeconds(31));
        int reads = bench.Broker.CallsOf(nameof(MemoryBroker.OrderStateAsync));
        for (int pass = 0; pass < 30; pass++)
        {
            await bench.After(TimeSpan.FromSeconds(1));
        }

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.Numbers.Entered), Is.EqualTo((TradeState.Open, 20m)));
        Assert.That(bench.Broker.CallsOf(nameof(MemoryBroker.OrderStateAsync)) - reads, Is.LessThanOrEqualTo(1));
        Assert.That(bench.Broker.Stops(true).Single().Lots, Is.EqualTo(2L));
    }

    // Finding B: the read of an entry not complete put off by the limiter does not stop the trade from closing at its end.
    [Test]
    public async Task A_paused_read_of_an_entry_not_complete_does_not_hold_the_close_at_the_end()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.FillAtOnce = false;
        Trade trade = await bench.Pending(target: null, after: TimeSpan.FromMinutes(2), ideaAgo: TimeSpan.Zero);
        await bench.Pass();
        bench.Broker.FillOrder(bench.Broker.Orders().Single().RequestId, 306.70m, 2);
        await bench.Pass();
        bench.Broker.FillAtOnce = true;
        bench.Broker.Fault = call => call == nameof(MemoryBroker.OrderStateAsync) ? bench.Broker.Paused(10) : null;

        await bench.After(TimeSpan.FromMinutes(3), 2);

        Assert.That((await ShareTraderBench.Read(trade.Id)).State, Is.AnyOf(TradeState.Closing, TradeState.Closed));
    }

    // Finding C: the stop order whose answer was lost was cancelled by hand; its key is told a duplicate with nothing found.
    // After a few tries the row is ended as a refusal and a new key goes.
    [Test]
    public async Task A_repeat_told_a_duplicate_with_nothing_found_gets_a_new_key()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.LostStopAnswers = 1;
        Trade trade = await bench.Pending(target: null, stopAttempts: 5);
        await bench.Pass(2);
        bench.Broker.CancelByHand(bench.Broker.Stops(true).Single().StopOrderId);

        for (int pass = 0; pass < 12; pass++)
        {
            await bench.After(TimeSpan.FromSeconds(20));
        }

        TradeBook book = await ShareTraderBench.Book(trade.Id);
        Assert.That(bench.Broker.Stops(true).Single().Kind, Is.EqualTo(BrokerStopKind.StopLoss));
        Assert.That(book.Orders.Where(order => order.Purpose == TradeOrderPurpose.Stop).Select(order => order.Status), Does.Contain(TradeOrderStatus.Rejected));
    }

    // Finding D: the owner bought the same share on the account while the entry was not complete: only what the entry order
    // executed is the trade's.
    [Test]
    public async Task The_entry_is_completed_only_by_what_its_order_executed()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.FillAtOnce = false;
        bench.Broker.Streams = false;
        bench.Broker.StageLots = 1;
        Trade trade = await bench.Pending(target: null);
        await bench.Pass();
        bench.Broker.FillOrder(bench.Broker.Orders().Single().RequestId, 306.70m, 2);
        bench.Broker.Holdings[(ShareTraderBench.BrokerAccount, ShareTraderBench.Uid)] += 50m;

        await bench.After(TimeSpan.FromSeconds(31), 2);
        await bench.After(TimeSpan.FromSeconds(61), 2);
        await bench.After(TimeSpan.FromSeconds(61), 2);

        Assert.That((await ShareTraderBench.Read(trade.Id)).Numbers.Entered, Is.EqualTo(20m));
    }
}
