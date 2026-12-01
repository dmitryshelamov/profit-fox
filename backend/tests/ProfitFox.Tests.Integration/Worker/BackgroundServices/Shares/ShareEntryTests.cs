using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Fakes.Exchange;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Shares;

/// <summary>
///     Change take-moex-idea-trades, tasks 8.1 and 8.2 (design.md, decisions 3, 4, 14 and 16): the entry into a share goes as
///     a market order in lots, without the consent to an uncovered position for a long and with it for a short, only in the
///     continuous trading of the main session and with the switches of the server on; an answer not known is no refusal, and
///     the position of the account decides about an order the broker does not find.
/// </summary>
[NonParallelizable]
public sealed class ShareEntryTests
{
    // Spec idea-trades «Своих рублей хватает», «Стоп и цель поставлены», spec trade-risk «Стоп после входа».
    [Test]
    public async Task A_long_goes_without_the_consent_and_its_stop_and_target_are_placed_on_the_next_pass()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.Rubles = 15000m;
        Trade trade = await bench.Pending();

        await bench.Pass();
        Trade opened = await ShareTraderBench.Read(trade.Id);
        await bench.Pass();

        (Guid _, BrokerOrder order) = bench.Broker.Orders().Single();
        Assert.Multiple(() =>
        {
            Assert.That((order.Side, order.Lots, order.ConfirmMargin), Is.EqualTo((TradeSide.Long, 3L, false)));
            Assert.That((opened.State, opened.Numbers.Entered), Is.EqualTo((TradeState.Open, 30m)));
            Assert.That(bench.Broker.Stops(true).Select(stop => (stop.Kind, stop.Side, stop.Lots, stop.StopPrice)), Is.EquivalentTo(new[]
            {
                (BrokerStopKind.StopLoss, TradeSide.Short, 3L, 298.00m),
                (BrokerStopKind.TakeProfit, TradeSide.Short, 3L, 318.00m)
            }));
        });
    }

    // Spec idea-trades «Сделка по акции без цели».
    [Test]
    public async Task A_trade_without_a_target_gets_only_its_stop_loss()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        await bench.Open(target: null);

        Assert.That(bench.Broker.Stops(true).Select(stop => stop.Kind), Is.EqualTo(new[] { BrokerStopKind.StopLoss }));
    }

    // Spec idea-trades «Шорт разрешён»: the sell of a short carries the consent to an uncovered position.
    [Test]
    public async Task A_short_goes_with_the_consent_and_its_stop_buys_back()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        await bench.Open(TradeSide.Short);

        Assert.Multiple(() =>
        {
            Assert.That(bench.Broker.Orders().Single().Order.ConfirmMargin, Is.True);
            Assert.That(bench.Broker.Stops(true).Single(stop => stop.Kind == BrokerStopKind.StopLoss).Side, Is.EqualTo(TradeSide.Long));
        });
    }

    // Task 8.1: a short does not go while the shorts are off on the server.
    [Test]
    public async Task A_short_does_not_go_while_the_shorts_are_off_on_the_server()
    {
        ShareTraderBench bench = await ShareTraderBench.Start(shorts: false);
        Trade trade = await bench.Pending(TradeSide.Short);

        await bench.Pass();

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.Reason), Is.EqualTo((TradeState.Cancelled, "вход отменён: шорты по акциям выключены на сервере")));
        Assert.That(bench.Broker.Orders(), Is.Empty);
    }

    // Spec idea-trades «Рубли ушли между расчётом и заявкой».
    [Test]
    public async Task A_buy_the_broker_refuses_for_the_roubles_cancels_the_trade_with_its_reason()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.Rubles = 1000m;
        Trade trade = await bench.Pending();

        await bench.Pass();

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.Reason), Is.EqualTo((TradeState.Cancelled, "не хватает денег или бумаг (код 30034)")));
    }

    // Spec idea-trades «Сессия закрылась до отправки».
    [Test]
    public async Task An_entry_sent_after_the_end_of_the_continuous_trading_does_not_go()
    {
        ShareTraderBench bench = await ShareTraderBench.Start(18, 54);
        bench.Time.Advance(TimeSpan.FromSeconds(50));
        Trade trade = await bench.Pending();

        await bench.After(TimeSpan.FromSeconds(15));

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.Reason), Is.EqualTo((TradeState.Cancelled, "основная сессия закрыта")));
        Assert.That(bench.Broker.Orders(), Is.Empty);
    }

    // Spec idea-trades «Торги акцией остановлены»: the word of the broker holds the entry, it goes once the broker takes it.
    [Test]
    public async Task An_entry_waits_while_the_broker_does_not_take_market_orders_of_the_share()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.Statuses[ShareTraderBench.Uid] = new ShareTradingStatus(true, true, false);
        Trade trade = await bench.Pending();

        await bench.Pass();
        bool waited = (await ShareTraderBench.Read(trade.Id)).State == TradeState.Pending && bench.Broker.Orders().Count == 0;
        bench.Broker.Statuses.Remove(ShareTraderBench.Uid);
        await bench.After(TimeSpan.FromSeconds(6));

        Assert.That(waited, Is.True);
        Assert.That((await ShareTraderBench.Read(trade.Id)).State, Is.EqualTo(TradeState.Open));
    }

    // Spec idea-trades «Срок вызова истёк»: no answer is no refusal; the repeat carries the same key and makes no second order.
    [Test]
    public async Task An_order_without_an_answer_goes_again_with_the_same_key_and_the_broker_has_one()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.PostAnswers.Enqueue((new ExchangeAnswer(ExchangeAnswerKind.Temporary, ShareBrokerCodes.Unknown, "нет ответа"), false));
        Trade trade = await bench.Pending();

        await bench.Pass();
        TradeOrder first = (await ShareTraderBench.Book(trade.Id)).Orders.Single(order => order.Number == 1);
        await bench.After(TimeSpan.FromSeconds(3));

        Assert.Multiple(async () =>
        {
            Assert.That((first.Status, first.Attempts), Is.EqualTo((TradeOrderStatus.Pending, 1)));
            Assert.That((await ShareTraderBench.Read(trade.Id)).State, Is.EqualTo(TradeState.Open));
            Assert.That(bench.Broker.Orders().Single().RequestId, Is.EqualTo(first.RequestId));
        });
    }

    // Spec idea-trades «Заявка исполнилась молча»: the answer was lost, the order went; the repeat finds it and the trade opens.
    [Test]
    public async Task An_order_that_went_without_its_answer_opens_the_trade_by_its_fill()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.Streams = false;
        bench.Broker.PostAnswers.Enqueue((new ExchangeAnswer(ExchangeAnswerKind.Temporary, ShareBrokerCodes.Unknown, "нет ответа"), true));
        Trade trade = await bench.Pending();

        await bench.Pass();
        await bench.After(TimeSpan.FromSeconds(3));

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.Numbers.Entered), Is.EqualTo((TradeState.Open, 30m)));
        Assert.That(bench.Broker.Orders(), Has.Count.EqualTo(1));
    }

    // Spec idea-trades «Отказ с кодом».
    [Test]
    public async Task A_refusal_with_a_code_cancels_the_entry_with_the_phrase_and_the_code()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.PostAnswers.Enqueue((new ExchangeAnswer(ExchangeAnswerKind.Refused, "30079", "инструмент сейчас недоступен для торгов (код 30079)"), false));
        Trade trade = await bench.Pending();

        await bench.Pass();

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.Reason), Is.EqualTo((TradeState.Cancelled, "инструмент сейчас недоступен для торгов (код 30079)")));
    }

    // Spec idea-trades «Токен отклонён при отправке»: the order waits and the trade names the account; nothing is cancelled.
    [Test]
    public async Task A_token_the_broker_does_not_take_leaves_the_entry_waiting_with_the_account_named()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.Fault = call => call == nameof(MemoryBroker.PostOrderAsync) ? new ExchangeKeyRejectedException("token") : null;
        Trade trade = await bench.Pending();

        await bench.Pass();

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.Reason), Is.EqualTo((TradeState.Pending, "Т-Инвест не принимает токен аккаунта «Акции»")));
    }

    // Spec idea-trades «Поток раньше чтения», «Ответ потерялся, акция куплена»: past the wait, «not found» five times does
    // not cancel a trade whose shares are on the account.
    [Test]
    public async Task Past_its_wait_an_entry_not_found_but_bought_opens_by_the_position()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.Streams = false;
        bench.Broker.NotFoundReads = 100;
        bench.Broker.PostAnswers.Enqueue((new ExchangeAnswer(ExchangeAnswerKind.Temporary, ShareBrokerCodes.Unknown, "нет ответа"), true));
        Trade trade = await bench.Pending();
        await bench.Pass();

        await bench.After(TimeSpan.FromSeconds(31), 6);

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.Numbers.Entered), Is.EqualTo((TradeState.Open, 30m)));
        Assert.That(bench.Broker.Orders(), Has.Count.EqualTo(1));
    }

    // Spec idea-trades «Заявки нет и акций нет»: past the wait, five «not found» a second apart and no shares cancel it.
    [Test]
    public async Task Past_its_wait_an_entry_not_found_five_times_without_shares_is_cancelled()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.PostAnswers.Enqueue((new ExchangeAnswer(ExchangeAnswerKind.Temporary, ShareBrokerCodes.Unknown, "нет ответа"), false));
        Trade trade = await bench.Pending();
        await bench.Pass();
        bench.Time.Advance(TimeSpan.FromSeconds(31));

        var states = new List<TradeState>();
        for (int read = 0; read < ShareTrader.NotFoundReads; read++)
        {
            await bench.After(TimeSpan.FromSeconds(1));
            states.Add((await ShareTraderBench.Read(trade.Id)).State);
        }

        Assert.That(states.Take(ShareTrader.NotFoundReads - 1), Is.All.EqualTo(TradeState.Pending));
        Trade read2 = await ShareTraderBench.Read(trade.Id);
        Assert.That((read2.State, read2.Reason), Is.EqualTo((TradeState.Cancelled, "вход не ушёл вовремя")));
    }
}
