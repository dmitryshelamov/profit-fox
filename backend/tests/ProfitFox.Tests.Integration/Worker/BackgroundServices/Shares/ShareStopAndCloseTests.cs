using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Calendars;
using ProfitFox.Tests.Shared.Fakes.Exchange;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Shares;

/// <summary>
///     Change take-moex-idea-trades, tasks 8.3–8.5 (design.md, decisions 3, 5 and 6): the guard of the stop places the stop
///     orders after the entry and keeps the stop-loss on the quantity of the trade; the close goes only in the continuous
///     trading of the main session, after the broker takes market orders and the stop orders are cancelled; the stop order
///     left of a closed trade is cancelled.
/// </summary>
[NonParallelizable]
public sealed class ShareStopAndCloseTests
{
    // Spec trade-risk «Стоп-заявку сняли руками».
    [Test]
    public async Task A_stop_loss_taken_away_by_hand_is_placed_back_by_the_next_read()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        await bench.Open();
        string stop = bench.Broker.Stops(true).Single(order => order.Kind == BrokerStopKind.StopLoss).StopOrderId;

        bench.Broker.CancelByHand(stop);
        await bench.After(TimeSpan.FromSeconds(61));

        BrokerStopOrder placed = bench.Broker.Stops(true).Single(order => order.Kind == BrokerStopKind.StopLoss);
        Assert.That((placed.StopOrderId == stop, placed.Lots, placed.StopPrice), Is.EqualTo((false, 3L, 298.00m)));
    }

    // Spec trade-risk «Стоп-заявка не ставится», idea-trades «Цена стоп-заявки не принята».
    [Test]
    public async Task Three_refusals_of_the_stop_loss_close_the_trade_without_its_stop()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Pending(target: null);
        for (int refusal = 0; refusal < 3; refusal++)
        {
            bench.Broker.StopAnswers.Enqueue(new ExchangeAnswer(ExchangeAnswerKind.Refused, "30017", "брокер не принял цену (код 30017)"));
        }

        await bench.Pass(2);
        Trade first = await ShareTraderBench.Read(trade.Id);
        await bench.After(TimeSpan.FromSeconds(5), 2);
        await bench.After(TimeSpan.FromSeconds(5), 2);

        Assert.That((first.StopFailures, first.StopRefusal), Is.EqualTo((1, "Т-Инвест: брокер не принял цену (код 30017)")));
        TradeBook book = await ShareTraderBench.Book(trade.Id);
        Assert.That(book.Trade.State, Is.AnyOf(TradeState.Closing, TradeState.Closed));
        Assert.That(book.Orders.Single(order => order.Purpose == TradeOrderPurpose.Close).Reason, Is.EqualTo(TradeCloseReason.NoStop));
    }

    // Task 8.3: three timeouts in a row are no decision of the broker and do not close the trade.
    [Test]
    public async Task Three_stop_orders_without_an_answer_do_not_count_as_attempts()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Pending(target: null);
        for (int silence = 0; silence < 3; silence++)
        {
            bench.Broker.StopAnswers.Enqueue(new ExchangeAnswer(ExchangeAnswerKind.Temporary, ShareBrokerCodes.Unknown, "нет ответа"));
        }

        await bench.Pass(2);
        await bench.After(TimeSpan.FromSeconds(5), 2);
        await bench.After(TimeSpan.FromSeconds(10), 2);
        await bench.After(TimeSpan.FromSeconds(20), 2);

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.StopFailures), Is.EqualTo((TradeState.Open, 0)));
        Assert.That(bench.Broker.Stops(true).Single().Kind, Is.EqualTo(BrokerStopKind.StopLoss));
    }

    // Spec trade-risk «Стоп-заявка не ставится вечером»: the close «без стопа» written at 21:00 waits for the session.
    [Test]
    public async Task A_trade_without_its_stop_in_the_evening_waits_for_the_main_session()
    {
        ShareTraderBench bench = await ShareTraderBench.Start(18, 50);
        Trade trade = await bench.Open(target: null);
        bench.Broker.CancelByHand(bench.Broker.Stops(true).Single().StopOrderId);
        for (int refusal = 0; refusal < 3; refusal++)
        {
            bench.Broker.StopAnswers.Enqueue(new ExchangeAnswer(ExchangeAnswerKind.Refused, "30042", "не хватает обеспечения для маржинальной сделки (код 30042)"));
        }

        bench.Time.Advance(TimeSpan.FromHours(2));
        await bench.After(TimeSpan.FromSeconds(61), 2);
        await bench.After(TimeSpan.FromSeconds(10), 2);
        await bench.After(TimeSpan.FromSeconds(10), 2);

        TradeBook book = await ShareTraderBench.Book(trade.Id);
        TradeOrder close = book.Orders.Single(order => order.Purpose == TradeOrderPurpose.Close);
        Assert.Multiple(() =>
        {
            Assert.That((book.Trade.State, close.Reason, close.Status), Is.EqualTo((TradeState.Closing, (TradeCloseReason?)TradeCloseReason.NoStop, TradeOrderStatus.Pending)));
            Assert.That(close.NextAttemptAt, Is.EqualTo(MoexDays.Msk(2026, 12, 2, 10)));
            Assert.That(close.Refusal, Does.StartWith("ждёт открытия основной сессии"));
            Assert.That(bench.Broker.Orders(), Has.Count.EqualTo(1), "only the entry went");
        });
    }

    // Spec idea-trades «Часть продали руками»: the stop orders go on the rest.
    [Test]
    public async Task A_part_sold_by_hand_moves_the_stop_orders_to_the_rest()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open();

        bench.Broker.Trade(ShareTraderBench.BrokerAccount, ShareTraderBench.Uid, TradeSide.Short, 10m, 307.00m);
        await bench.Pass(2);

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.Numbers.Held), Is.EqualTo((TradeState.Open, 20m)));
        Assert.That(bench.Broker.Stops(true).Select(order => (order.Kind, order.Lots)), Is.EquivalentTo(new[] { (BrokerStopKind.StopLoss, 2L), (BrokerStopKind.TakeProfit, 2L) }));
    }

    // Spec idea-trades «Закрытие по сроку», «Срок акции через ночь»: the end in trading time; the close goes once the broker
    // takes market orders, after both stop orders are cancelled.
    [Test]
    public async Task At_its_end_in_trading_time_the_stop_orders_are_cancelled_and_then_the_close_goes()
    {
        ShareTraderBench bench = await ShareTraderBench.Start(17, 10);
        Trade trade = await bench.Open(after: TimeSpan.FromHours(4), ideaAgo: TimeSpan.FromMinutes(10));

        bench.Time.Advance(TimeSpan.FromHours(1.5));
        await bench.Pass();
        Trade evening = await ShareTraderBench.Read(trade.Id);
        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 2, 12, 5));
        await bench.Pass(2);

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.Multiple(() =>
        {
            Assert.That(evening.State, Is.EqualTo(TradeState.Open), "the end stands while the session is closed");
            Assert.That((read.State, read.CloseReason), Is.EqualTo((TradeState.Closed, (TradeCloseReason?)TradeCloseReason.Time)));
            Assert.That(bench.Broker.Stops(true), Is.Empty);
            int cancels = bench.Broker.Calls.IndexOf(nameof(MemoryBroker.CancelStopOrderAsync));
            int close = bench.Broker.Calls.LastIndexOf(nameof(MemoryBroker.PostOrderAsync));
            Assert.That(cancels, Is.LessThan(close), "the stop orders are cancelled before the close");
        });
    }

    // Spec idea-trades «„Закрыть по рынку“ вечером», «Сессия открылась».
    [Test]
    public async Task A_close_by_hand_in_the_evening_waits_with_its_stop_and_goes_at_the_open()
    {
        ShareTraderBench bench = await ShareTraderBench.Start(18, 50);
        Trade trade = await bench.Open();
        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 1, 21));
        await ShareTraderBench.Trades.ChangeAsync(trade.Id, null, book => TradeEventHandler.AddClose(book, TradeCloseReason.Manual, bench.Time.GetUtcNow()), null, CancellationToken.None);

        await bench.Pass();
        TradeBook waiting = await ShareTraderBench.Book(trade.Id);
        int stops = bench.Broker.Stops(true).Count;
        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 2, 10));
        await bench.Pass(2);

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.Multiple(() =>
        {
            Assert.That(waiting.Orders.Single(order => order.Purpose == TradeOrderPurpose.Close).NextAttemptAt, Is.EqualTo(MoexDays.Msk(2026, 12, 2, 10)));
            Assert.That(stops, Is.EqualTo(2), "the stop and the target stay at the broker while the close waits");
            Assert.That((read.State, read.CloseReason), Is.EqualTo((TradeState.Closed, (TradeCloseReason?)TradeCloseReason.Manual)));
        });
    }

    // Spec idea-trades «Первая минута сессии».
    [Test]
    public async Task In_the_first_minute_the_close_waits_with_its_stop_orders_while_the_broker_does_not_take_orders()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open();
        await ShareTraderBench.Trades.ChangeAsync(trade.Id, null, book => TradeEventHandler.AddClose(book, TradeCloseReason.Manual, bench.Time.GetUtcNow()), null, CancellationToken.None);
        bench.Broker.Statuses[ShareTraderBench.Uid] = new ShareTradingStatus(false, true, false);

        await bench.Pass();

        Assert.That((await ShareTraderBench.Read(trade.Id)).State, Is.EqualTo(TradeState.Closing));
        Assert.That(bench.Broker.Stops(true), Has.Count.EqualTo(2));
        Assert.That(bench.Broker.Orders(), Has.Count.EqualTo(1));
    }

    // Spec idea-trades «Закрытие отложено после снятия».
    [Test]
    public async Task A_close_the_broker_put_off_after_the_stop_orders_were_cancelled_gets_its_stop_back()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open();
        await ShareTraderBench.Trades.ChangeAsync(trade.Id, null, book => TradeEventHandler.AddClose(book, TradeCloseReason.Manual, bench.Time.GetUtcNow()), null, CancellationToken.None);
        bench.Broker.PostAnswers.Enqueue((new ExchangeAnswer(ExchangeAnswerKind.Temporary, ShareBrokerCodes.SessionClosed, "сессия закрыта (код 30098)"), false));

        await bench.Pass();
        await bench.Pass();

        Assert.That((await ShareTraderBench.Read(trade.Id)).State, Is.EqualTo(TradeState.Closing));
        Assert.That(bench.Broker.Stops(true).Select(order => order.Kind), Is.EqualTo(new[] { BrokerStopKind.StopLoss }));
    }

    // Spec idea-trades «Стоп сработал, пока ждали», «Позиции уже нет»: no close goes when the position is gone.
    [Test]
    public async Task A_stop_that_filled_while_the_close_waited_closes_the_trade_by_the_stop_and_no_close_goes()
    {
        ShareTraderBench bench = await ShareTraderBench.Start(18, 50);
        Trade trade = await bench.Open();
        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 1, 21));
        await ShareTraderBench.Trades.ChangeAsync(trade.Id, null, book => TradeEventHandler.AddClose(book, TradeCloseReason.Manual, bench.Time.GetUtcNow()), null, CancellationToken.None);
        await bench.Pass();

        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 2, 9, 55));
        bench.Broker.Trigger(bench.Broker.Stops(true).Single(order => order.Kind == BrokerStopKind.StopLoss).StopOrderId, 297.50m);
        await bench.Pass();
        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 2, 10));
        await bench.Pass(2);

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.CloseReason), Is.EqualTo((TradeState.Closed, (TradeCloseReason?)TradeCloseReason.Stop)));
        Assert.That(bench.Broker.Orders(), Has.Count.EqualTo(1), "only the entry went");
        Assert.That(bench.Broker.Stops(true), Is.Empty, "the target is cancelled");
    }

    // Spec idea-trades «Календарь не знает день».
    [Test]
    public async Task A_close_waits_a_minute_at_a_time_while_the_calendar_does_not_know_the_next_day()
    {
        var day = new DateOnly(2026, 12, 1);
        ShareTraderBench bench = await ShareTraderBench.Start(18, 50, calendar: MoexDays.Calendar(day.AddDays(-7), day.AddDays(1)));
        Trade trade = await bench.Open();
        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 1, 21));
        await ShareTraderBench.Trades.ChangeAsync(trade.Id, null, book => TradeEventHandler.AddClose(book, TradeCloseReason.Manual, bench.Time.GetUtcNow()), null, CancellationToken.None);

        await bench.Pass();

        TradeOrder close = (await ShareTraderBench.Book(trade.Id)).Orders.Single(order => order.Purpose == TradeOrderPurpose.Close);
        Assert.That((close.NextAttemptAt, close.Refusal), Is.EqualTo((MoexDays.Msk(2026, 12, 1, 21, 1), "ждёт открытия основной сессии")));
    }

    // Spec idea-trades «Сработала цель»: the stop-loss left is cancelled once the close is known.
    [Test]
    public async Task When_the_target_filled_the_stop_loss_is_cancelled()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open();

        bench.Broker.Trigger(bench.Broker.Stops(true).Single(order => order.Kind == BrokerStopKind.TakeProfit).StopOrderId, 318.10m);
        await bench.Pass(2);

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.CloseReason), Is.EqualTo((TradeState.Closed, (TradeCloseReason?)TradeCloseReason.Target)));
        Assert.That(bench.Broker.Stops(true), Is.Empty);
    }

    // Spec idea-trades «Снять не удаётся»: the stop order left is tried again and the trade says so meanwhile.
    [Test]
    public async Task A_stop_order_the_broker_does_not_cancel_is_tried_again_and_kept_with_its_refusal()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open();
        bench.Broker.SilentCancels = 3;

        bench.Broker.Trigger(bench.Broker.Stops(true).Single(order => order.Kind == BrokerStopKind.TakeProfit).StopOrderId, 318.10m);
        await bench.Pass(2);
        TradeOrder left = (await ShareTraderBench.Book(trade.Id)).Orders.Single(order => order.Purpose == TradeOrderPurpose.Stop && order.Status == TradeOrderStatus.Sent);
        await bench.After(TimeSpan.FromSeconds(5));
        await bench.After(TimeSpan.FromSeconds(10));
        await bench.After(TimeSpan.FromSeconds(20));

        Assert.That(left.Refusal, Is.EqualTo("Т-Инвест не снял стоп-заявку: нет ответа"));
        Assert.That(bench.Broker.Stops(true), Is.Empty, "cancelled once the broker answered");
    }

    // Spec idea-trades «Оставшаяся заявка сработала»: a stop order of a closed short that filled is told as such.
    [Test]
    public async Task A_stop_order_left_that_filled_after_the_close_is_kept_as_filled_with_the_position_named()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open(TradeSide.Short);
        bench.Broker.SilentCancels = 1;
        bench.Broker.Trigger(bench.Broker.Stops(true).Single(order => order.Kind == BrokerStopKind.TakeProfit).StopOrderId, 296.00m);
        await bench.Pass(2);
        string stop = bench.Broker.Stops(true).Single().StopOrderId;

        bench.Broker.Trigger(stop, 316.50m, stream: false);
        await bench.After(TimeSpan.FromSeconds(5));

        TradeOrder row = (await ShareTraderBench.Book(trade.Id)).Orders.Single(order => order.Purpose == TradeOrderPurpose.Stop);
        Assert.That((row.Status, row.Refusal), Is.EqualTo((TradeOrderStatus.Filled, "исполнилась после закрытия сделки: на счёте позиция не из сделки")));
    }

    // Spec idea-trades «Поток брокера оборвался»: the target fills while the stream is lost; the poll tells it within 5 s.
    [Test]
    public async Task With_the_stream_lost_a_filled_target_is_known_by_the_poll_within_five_seconds()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open();
        bench.Broker.Stream(ExchangeStreamState.Lost);
        await bench.Pass();

        bench.Broker.Trigger(bench.Broker.Stops(true).Single(order => order.Kind == BrokerStopKind.TakeProfit).StopOrderId, 318.20m, stream: false);
        await bench.After(TimeSpan.FromSeconds(3));
        await bench.After(TimeSpan.FromSeconds(1));

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.CloseReason), Is.EqualTo((TradeState.Closed, (TradeCloseReason?)TradeCloseReason.Target)));
        Assert.That((await BenchServices.Get<IExchangeAccountRepository>().FindAsync(bench.Account.Id, CancellationToken.None))!.Feed, Is.EqualTo("poll"));
    }

    // Spec idea-trades «Стенд проспал срок акции»: the end came at 18:30 while the bench did not run; the close is written at
    // 19:10 and goes at 10:00 of the next trading day.
    [Test]
    public async Task An_end_passed_while_the_bench_slept_closes_at_the_next_open()
    {
        ShareTraderBench bench = await ShareTraderBench.Start(14, 30);
        Trade trade = await bench.Open(after: TimeSpan.FromHours(4), ideaAgo: TimeSpan.Zero);

        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 1, 19, 10));
        await bench.Pass();
        TradeOrder close = (await ShareTraderBench.Book(trade.Id)).Orders.Single(order => order.Purpose == TradeOrderPurpose.Close);
        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 2, 10));
        await bench.Pass(2);

        Assert.That((close.Reason, close.NextAttemptAt), Is.EqualTo(((TradeCloseReason?)TradeCloseReason.Time, MoexDays.Msk(2026, 12, 2, 10))));
        Assert.That((await ShareTraderBench.Read(trade.Id)).CloseReason, Is.EqualTo(TradeCloseReason.Time));
    }

    // Spec idea-trades «Лимит запросов брокера»: the close is written and goes once the pause of the broker ends.
    [Test]
    public async Task Within_a_pause_of_the_limiter_the_close_is_written_and_goes_after_it()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open(after: TimeSpan.FromMinutes(15), ideaAgo: TimeSpan.Zero);
        DateTimeOffset until = bench.Time.GetUtcNow().AddMinutes(25);
        bench.Broker.Fault = call => call == nameof(MemoryBroker.TradingStatusAsync) && bench.Time.GetUtcNow() < until ? bench.Broker.Paused((until - bench.Time.GetUtcNow()).TotalMinutes) : null;

        await bench.After(TimeSpan.FromMinutes(16));
        TradeBook waiting = await ShareTraderBench.Book(trade.Id);
        bench.Time.SetUtcNow(until);
        await bench.Pass(2);

        Assert.That((waiting.Trade.State, waiting.Orders.Single(order => order.Purpose == TradeOrderPurpose.Close).NextAttemptAt), Is.EqualTo((TradeState.Closing, until)));
        Assert.That((await ShareTraderBench.Read(trade.Id)).State, Is.EqualTo(TradeState.Closed));
    }
}
