using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Fakes.Exchange;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Shares;

/// <summary>
///     Change take-moex-idea-trades, the fourth round of the review: a repeat of a stop order told 30057 counts only when the
///     account was read and holds no such stop order; a stop order without its date or with the clock of the broker apart is
///     still taken by its row; an entry ended short makes the trade as large as what it holds; a read of an entry not
///     complete is spaced whatever it answers and never stops the trade.
/// </summary>
[NonParallelizable]
public sealed class ShareFourthRoundTests
{
    // Findings 1 and 2: the stop-loss was placed while its answer was lost, and the clock of the broker is two minutes apart,
    // so it falls out of the window of the row; the repeats are told 30057. The stop is not given up for a second one.
    [Test]
    public async Task A_stop_order_held_at_the_broker_out_of_the_window_is_not_given_up_for_a_second()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.LostStopAnswers = 1;
        bench.Broker.StopClockSkew = TimeSpan.FromMinutes(-2);
        Trade trade = await bench.Pending(target: null);
        await bench.Pass(2);

        for (int pass = 0; pass < 12; pass++)
        {
            await bench.After(TimeSpan.FromSeconds(20));
        }

        Assert.That(bench.Broker.AllStops(), Has.Count.EqualTo(1), "no second stop-loss with a new key");
        Assert.That((await ShareTraderBench.Book(trade.Id)).Orders.Where(order => order.Purpose == TradeOrderPurpose.Stop).Select(order => order.Status), Has.None.EqualTo(TradeOrderStatus.Rejected));
    }

    // Finding 2: a stop order the broker tells without its date is taken by its row, and the close cancels it at the broker.
    [Test]
    public async Task A_stop_order_without_its_date_is_taken_by_its_row_and_cancelled_at_the_close()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.LostStopAnswers = 1;
        bench.Broker.StopDatesMissing = true;
        Trade trade = await bench.Pending(TradeSide.Short, target: null);
        await bench.Pass(2);
        await bench.After(TimeSpan.FromSeconds(5), 2);
        TradeOrder row = (await ShareTraderBench.Book(trade.Id)).Orders.Single(order => order.Purpose == TradeOrderPurpose.Stop);

        await ShareTraderBench.Trades.ChangeAsync(trade.Id, null, book => TradeEventHandler.AddClose(book, TradeCloseReason.Manual, bench.Time.GetUtcNow()), null, CancellationToken.None);
        await bench.Pass(2);

        Assert.That((row.Status, row.ExchangeOrderId), Is.EqualTo((TradeOrderStatus.Sent, bench.Broker.AllStops().Single().StopOrderId)));
        Assert.That(bench.Broker.Stops(true), Is.Empty);
    }

    // Finding 6: the answers «a repeat, and nothing found» count in a row; another answer between them starts the count anew.
    [Test]
    public async Task Only_repeats_in_a_row_give_the_key_up()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        var repeat = new ExchangeAnswer(ExchangeAnswerKind.Temporary, ShareBrokerCodes.Duplicate, "запрос с таким ключом уже был (код 30057)");
        bench.Broker.StopAnswers.Enqueue(repeat);
        bench.Broker.StopAnswers.Enqueue(new ExchangeAnswer(ExchangeAnswerKind.Temporary, ShareBrokerCodes.Unknown, "нет ответа"));
        bench.Broker.StopAnswers.Enqueue(repeat);
        bench.Broker.StopAnswers.Enqueue(repeat);
        Trade trade = await bench.Pending(target: null);
        await bench.Pass(2);

        for (int pass = 0; pass < 4; pass++)
        {
            await bench.After(TimeSpan.FromSeconds(20));
        }

        TradeBook book = await ShareTraderBench.Book(trade.Id);
        Assert.That(book.Orders.Where(order => order.Purpose == TradeOrderPurpose.Stop).Select(order => order.Status), Has.None.EqualTo(TradeOrderStatus.Rejected));
        Assert.That(book.Trade.StopFailures, Is.Zero);
    }

    // Finding 4: the exchange ended the entry with 2 lots of 3: the trade is of 2 lots and its amount follows; a position
    // larger than the trade is an error of it.
    [Test]
    public async Task An_entry_ended_short_makes_the_trade_as_large_as_it_holds()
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
        Trade ended = await ShareTraderBench.Read(trade.Id);

        bench.Broker.Trade(ShareTraderBench.BrokerAccount, ShareTraderBench.Uid, TradeSide.Long, 10m, 307.00m);
        await bench.Pass();

        Assert.That((ended.Quantity, ended.Amount), Is.EqualTo((20m, 6134.00m)));
        Assert.That((await ShareTraderBench.Read(trade.Id)).State, Is.EqualTo(TradeState.Error));
    }

    // Finding 5: the broker does not answer the read of an entry not complete: neither the entry nor the fee of its fills is
    // read every pass.
    [Test]
    public async Task An_unanswered_read_of_an_entry_not_complete_is_spaced()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.FillAtOnce = false;
        await bench.Pending(target: null);
        await bench.Pass();
        bench.Broker.FillOrder(bench.Broker.Orders().Single().RequestId, 306.70m, 2);
        await bench.Pass();
        bench.Broker.Fault = call => call == nameof(MemoryBroker.OrderStateAsync) ? new ExchangeUnavailableException("T-Invest is unavailable: DeadlineExceeded") : null;
        await bench.After(TimeSpan.FromSeconds(31));
        int reads = bench.Broker.CallsOf(nameof(MemoryBroker.OrderStateAsync));

        for (int pass = 0; pass < 20; pass++)
        {
            await bench.After(TimeSpan.FromSeconds(1));
        }

        Assert.That(bench.Broker.CallsOf(nameof(MemoryBroker.OrderStateAsync)) - reads, Is.LessThanOrEqualTo(1));
    }

    // Finding 5: a numbered refusal of the read and a token the broker does not take do not stop the close at the end.
    [TestCase("refusal")]
    [TestCase("token")]
    public async Task A_refused_read_of_an_entry_not_complete_does_not_hold_the_close_at_the_end(string kind)
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.FillAtOnce = false;
        Trade trade = await bench.Pending(target: null, after: TimeSpan.FromMinutes(2), ideaAgo: TimeSpan.Zero);
        await bench.Pass();
        bench.Broker.FillOrder(bench.Broker.Orders().Single().RequestId, 306.70m, 2);
        await bench.Pass();
        bench.Broker.FillAtOnce = true;
        bench.Broker.Fault = call => call == nameof(MemoryBroker.OrderStateAsync)
            ? kind == "token" ? new ExchangeKeyRejectedException("revoked") : new ExchangeException("брокер отказал, код 30052")
            : null;

        await bench.After(TimeSpan.FromMinutes(3), 2);

        Assert.That((await ShareTraderBench.Read(trade.Id)).State, Is.AnyOf(TradeState.Closing, TradeState.Closed));
    }
}
