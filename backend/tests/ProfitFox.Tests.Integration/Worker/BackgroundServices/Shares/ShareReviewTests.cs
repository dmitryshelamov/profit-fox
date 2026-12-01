using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Fakes.Exchange;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Shares;

/// <summary>
///     Change take-moex-idea-trades, the second round of the review: a stop order whose answer was lost keeps its key and is
///     never left at the broker tied to no row; a refused close gives the trade its stop orders back; an order the broker
///     tells filled before its stages is not left without its fills; a stop that filled between two reads is not placed
///     anew; the close buys or sells what the broker holds; a price put off by the limiter puts the entry off.
/// </summary>
[NonParallelizable]
public sealed class ShareReviewTests
{
    // Finding 1: the answer of the stop-loss lost, the broker placed it; the repeat carries the same key or takes the one
    // there, and the broker holds one stop-loss of the trade.
    [Test]
    public async Task A_stop_order_whose_answer_was_lost_is_not_placed_twice()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.LostStopAnswers = 1;
        Trade trade = await bench.Pending(target: null);

        await bench.Pass(2);
        await bench.After(TimeSpan.FromSeconds(5), 2);
        await bench.After(TimeSpan.FromSeconds(61), 2);

        TradeOrder row = (await ShareTraderBench.Book(trade.Id)).Orders.Single(order => order.Purpose == TradeOrderPurpose.Stop);
        BrokerStopOrder placed = bench.Broker.Stops(true).Single();
        Assert.Multiple(() =>
        {
            Assert.That(bench.Broker.AllStops(), Has.Count.EqualTo(1), "no second stop-loss went with a new key");
            Assert.That((row.Status, row.ExchangeOrderId), Is.EqualTo((TradeOrderStatus.Sent, placed.StopOrderId)));
        });
    }

    // Finding 1: the close cancels at the broker a stop order whose answer was lost, not only its row.
    [Test]
    public async Task A_close_cancels_at_the_broker_a_stop_order_whose_answer_was_lost()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.LostStopAnswers = 1;
        Trade trade = await bench.Pending(TradeSide.Short, target: null);
        await bench.Pass(2);
        Assert.That(bench.Broker.Stops(true), Has.Count.EqualTo(1));

        await ShareTraderBench.Trades.ChangeAsync(trade.Id, null, book => TradeEventHandler.AddClose(book, TradeCloseReason.Manual, bench.Time.GetUtcNow()), null, CancellationToken.None);
        await bench.Pass(2);

        Assert.That((await ShareTraderBench.Read(trade.Id)).State, Is.EqualTo(TradeState.Closed));
        Assert.That(bench.Broker.Stops(true), Is.Empty, "no buy of a short is left at the broker");
    }

    // Finding 1: a part sold by hand while the stop-loss had no answer: the old one is cancelled before a new key goes.
    [Test]
    public async Task A_stop_order_without_its_answer_is_cancelled_before_one_on_the_rest_goes()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.LostStopAnswers = 1;
        Trade trade = await bench.Pending(target: null);
        await bench.Pass(2);

        bench.Broker.Trade(ShareTraderBench.BrokerAccount, ShareTraderBench.Uid, TradeSide.Short, 10m, 307.00m);
        await bench.After(TimeSpan.FromSeconds(5), 2);

        Assert.That((await ShareTraderBench.Read(trade.Id)).Numbers.Held, Is.EqualTo(20m));
        Assert.That(bench.Broker.Stops(true).Select(order => order.Lots), Is.EqualTo(new[] { 2L }));
    }

    // Finding 2: the broker refuses the close at the end: the stop and the target come back, and the close is tried again
    // only after a pause.
    [Test]
    public async Task A_refused_close_gives_the_trade_its_stop_orders_back_and_waits_before_the_next()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open(after: TimeSpan.FromMinutes(15), ideaAgo: TimeSpan.Zero);
        bench.Broker.PostAnswers.Enqueue((new ExchangeAnswer(ExchangeAnswerKind.Refused, "30042", "не хватает обеспечения для маржинальной сделки (код 30042)"), false));

        await bench.After(TimeSpan.FromMinutes(16));
        Trade refused = await ShareTraderBench.Read(trade.Id);
        await bench.Pass();

        Assert.Multiple(() =>
        {
            Assert.That(refused.State, Is.EqualTo(TradeState.Open));
            Assert.That(bench.Broker.Stops(true).Select(order => order.Kind), Is.EquivalentTo(new[] { BrokerStopKind.StopLoss, BrokerStopKind.TakeProfit }));
            Assert.That(bench.Broker.Orders(), Has.Count.EqualTo(1), "only the entry went; the refused close was not sent");
        });
    }

    // Finding 4: the broker tells the entry filled while its stages show nothing: the trade does not stay waiting with a
    // filled order, it opens by the position of the account and gets its stop.
    [Test]
    public async Task An_entry_told_filled_without_its_stages_opens_by_the_position_and_gets_its_stop()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.Streams = false;
        bench.Broker.StageLots = 0;
        Trade trade = await bench.Pending(target: null);

        await bench.Pass();
        await bench.After(TimeSpan.FromSeconds(31), 2);
        await bench.After(TimeSpan.FromSeconds(31), 2);

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.Numbers.Entered), Is.EqualTo((TradeState.Open, 30m)));
        Assert.That(bench.Broker.Stops(true).Single().Lots, Is.EqualTo(3L));
    }

    // Finding 4: the stages show one lot of three: the rest is taken from the position and the stop goes on three.
    [Test]
    public async Task An_entry_with_part_of_its_stages_is_completed_by_the_position_and_the_stop_covers_all()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.Streams = false;
        bench.Broker.StageLots = 1;
        Trade trade = await bench.Pending(target: null);

        await bench.Pass();
        await bench.After(TimeSpan.FromSeconds(31), 2);
        await bench.After(TimeSpan.FromSeconds(31), 2);

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.Numbers.Entered), Is.EqualTo((TradeState.Open, 30m)));
        Assert.That(bench.Broker.Stops(true).Single().Lots, Is.EqualTo(3L));
    }

    // Finding 5: the stop-loss fills between the read of the position and the read of the stop orders: no new stop goes on an
    // empty position.
    [Test]
    public async Task A_stop_filled_between_two_reads_is_not_placed_again()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open(target: null);
        bench.Broker.Streams = false;
        string stop = bench.Broker.Stops(true).Single().StopOrderId;
        bool fired = false;
        bench.Broker.Fault = call =>
        {
            if (call == nameof(MemoryBroker.StopOrdersAsync) && !fired)
            {
                fired = true;
                bench.Broker.Trigger(stop, 297.00m, stream: false);
            }

            return null;
        };

        await bench.After(TimeSpan.FromSeconds(61));

        Assert.That(bench.Broker.AllStops(), Has.Count.EqualTo(1), "no stop-loss was placed on the empty position");
        Assert.That((await ShareTraderBench.Read(trade.Id)).State, Is.AnyOf(TradeState.Open, TradeState.Closed));
    }

    // Finding 6: part of a short bought back while its fills are not written: the close buys only what the broker holds.
    [Test]
    public async Task The_close_buys_back_only_what_the_broker_holds()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open(TradeSide.Short, target: null);
        bench.Broker.Holdings[(ShareTraderBench.BrokerAccount, ShareTraderBench.Uid)] = -20m;

        await ShareTraderBench.Trades.ChangeAsync(trade.Id, null, book => TradeEventHandler.AddClose(book, TradeCloseReason.Manual, bench.Time.GetUtcNow()), null, CancellationToken.None);
        await bench.Pass();

        BrokerOrder close = bench.Broker.Orders().Select(order => order.Order).Last();
        Assert.That((close.Side, close.Lots), Is.EqualTo((TradeSide.Long, 2L)));
    }

    // Finding 7: the price of the broker put off by the limiter puts the entry off; once read, its checks still decide.
    [Test]
    public async Task A_price_put_off_by_the_limiter_puts_the_entry_off_and_its_checks_still_decide()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Pending();
        DateTimeOffset until = bench.Time.GetUtcNow().AddSeconds(20);
        bench.Broker.Prices[ShareTraderBench.Uid] = 290.00m;
        bench.Broker.Fault = call => call == nameof(MemoryBroker.LastPriceAsync) && bench.Time.GetUtcNow() < until ? bench.Broker.Paused((until - bench.Time.GetUtcNow()).TotalMinutes) : null;

        await bench.Pass();
        TradeOrder waiting = (await ShareTraderBench.Book(trade.Id)).Orders.Single();
        bench.Time.SetUtcNow(until);
        await bench.Pass();

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.Multiple(() =>
        {
            Assert.That(waiting.Status, Is.EqualTo(TradeOrderStatus.Pending));
            Assert.That(waiting.NextAttemptAt, Is.EqualTo(until).Within(TimeSpan.FromMilliseconds(1)));
            Assert.That(bench.Broker.Orders(), Is.Empty, "no order went without its checks");
            Assert.That((read.State, read.Reason), Is.EqualTo((TradeState.Cancelled, "вход отменён: цена 290 прошла стоп сделки 298")));
        });
    }
}
