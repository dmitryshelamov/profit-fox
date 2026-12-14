using Microsoft.Extensions.DependencyInjection;

using ProfitFox.Application.Commands.Trades.AddToTrade;
using ProfitFox.Application.Commands.Trades.SetTradeHandStop;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Integration.Application.Commands.Trades;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Trades;

/// <summary>
///     Change add-to-trade, tasks 4.1 and 4.3 (design.md, decisions 3 and 4; spec idea-trades «Добавка на бирже», spec
///     trade-risk «Стоп после добавки»): the trading Worker sends an add to the position of an open long of 0.001
///     <c>BTCUSDT</c> entered at 100000 with the stop at 97000 by the limit of 3 %, gives it up, and counts the stop of the
///     trade anew after its fills — on <see cref="Exchange.FakeBybit" />.
/// </summary>
public sealed partial class TraderWorkerTests
{
    private const string Btc = "BTCUSDT";

    // Spec idea-trades «Добавка исполнилась»; spec trade-risk «Добавка в плюсе подтягивает стоп».
    [Test]
    public async Task An_add_filled_makes_the_trade_bigger_with_the_mean_of_all_its_entries_and_pulls_the_stop_up_on_Bybit()
    {
        await _bench.Worker();
        Trade trade = await OpenBtc();
        _bench.Bybit.Price(Btc, 105000m);

        await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 105m));
        Trade added = await AddSettled(trade.Id);

        TradeOrder add = (await _bench.Orders(trade.Id)).Single(order => order.Purpose == TradeOrderPurpose.Add);
        TradeFill fill = (await _bench.Trades.FillsAsync(trade.Id, CancellationToken.None)).Single(found => found.Price == 105000m);
        await Poll.Until("the stop after the add is at Bybit", () => Task.FromResult(_bench.Bybit.PositionOf(TradeBench.MainKey, Btc)!.Stop == 99425m));
        Assert.Multiple(() =>
        {
            Assert.That((add.Status, fill.Kind, fill.Quantity), Is.EqualTo((TradeOrderStatus.Filled, FillKind.Entry, 0.001m)));
            Assert.That((added.State, added.Numbers.Entered, added.Numbers.Held, added.Numbers.EntryPrice), Is.EqualTo((TradeState.Open, 0.002m, 0.002m, (decimal?)102500m)));
            Assert.That((added.TotalAmount, added.Target, added.Leverage), Is.EqualTo((205m, trade.Target, 3)));
            Assert.That((added.LimitBase, added.Stop, added.StopSource), Is.EqualTo((102500m, 99425m, StopSource.Limit)));
            Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Btc)!.Size, Is.EqualTo(0.002m));
            Assert.That(_bench.Bybit.OrdersOf(TradeBench.MainKey).Last().Request, Is.EqualTo(new ExchangeOrderRequest(Btc, TradeSide.Long, 0.001m, add.LinkId, null, null, false)));
            Assert.That(_bench.CallsOf("set-leverage"), Is.EqualTo(1), "the leverage stays from the entry");
        });
        Assert.That((await _bench.Read(trade.Id)).StopMoved, Is.False);
    }

    // Spec idea-trades «Цена прошла стоп до отправки»: the stop at Bybit was taken away by hand, so the price past it closes
    // nothing there.
    [Test]
    public async Task An_add_whose_price_passed_the_stop_before_the_send_is_cancelled_and_nothing_goes()
    {
        WorkerHost worker = await _bench.Worker();
        Trade trade = await OpenBtc();
        await _bench.Stop(worker);
        await _bench.Pretend();
        await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 100m));
        _bench.Bybit.StopByHand(TradeBench.MainKey, Btc, null);
        _bench.Bybit.Price(Btc, 96900m);
        await _bench.Forget();

        await _bench.Worker("trader-2");
        TradeOrder add = await AddEnded(trade.Id);

        Trade read = await _bench.Read(trade.Id);
        Assert.Multiple(() =>
        {
            Assert.That((add.Status, add.Refusal), Is.EqualTo((TradeOrderStatus.Cancelled, (string?)"цена 96900 прошла стоп сделки 97000")));
            Assert.That(_bench.Bybit.OrdersOf(TradeBench.MainKey).Any(order => order.Request.LinkId == add.LinkId), Is.False);
            Assert.That((read.Numbers.Held, read.AddedAmount, read.TotalAmount), Is.EqualTo((0.001m, 0m, 100m)));
            Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Btc)!.Size, Is.EqualTo(0.001m));
        });
    }

    // Spec idea-trades «Ответ потерян».
    [Test]
    public async Task An_add_whose_answer_was_lost_is_one_order_and_one_buy_at_Bybit()
    {
        await _bench.Worker();
        Trade trade = await OpenBtc();
        _bench.Main.Answer("order-create", new ExchangeAnswer(ExchangeAnswerKind.Temporary, "lost"));

        await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 100m));
        Trade added = await AddSettled(trade.Id);

        Assert.Multiple(() =>
        {
            Assert.That(_bench.Bybit.OrdersOf(TradeBench.MainKey), Has.Count.EqualTo(2), "the entry and one add");
            Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Btc)!.Size, Is.EqualTo(0.002m));
            Assert.That((added.Numbers.Held, added.TotalAmount), Is.EqualTo((0.002m, 200m)));
        });
    }

    // Spec idea-trades «Цена ушла в сторону сделки»: counted at 105000, at the send the price is 105700, the drift 0.5 %.
    [Test]
    public async Task An_add_whose_price_went_past_the_drift_in_the_way_of_the_trade_is_cancelled()
    {
        WorkerHost worker = await _bench.Worker();
        Trade trade = await OpenBtc();
        await _bench.Stop(worker);
        await _bench.Pretend();
        _bench.Bybit.Price(Btc, 105000m);
        await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 105m));
        _bench.Bybit.Price(Btc, 105700m);
        await _bench.Forget();

        await _bench.Worker("trader-2");
        TradeOrder add = await AddEnded(trade.Id);

        Assert.Multiple(() =>
        {
            Assert.That(add.Status, Is.EqualTo(TradeOrderStatus.Cancelled));
            Assert.That(add.Refusal, Does.StartWith("цена 105700 ушла от цены клика добавки 105000 в сторону сделки на 0.67 %"));
            Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Btc)!.Size, Is.EqualTo(0.001m));
        });
        Trade read = await _bench.Read(trade.Id);
        Assert.That((read.State, read.AddedAmount), Is.EqualTo((TradeState.Open, 0m)));
    }

    // Spec idea-trades «Добавка на бирже»: an add Bybit does not take within the wait for the entry is cancelled; the trade stays
    // open with its position, and its sum is no longer in the trade.
    [Test]
    public async Task An_add_Bybit_does_not_take_within_the_wait_is_cancelled_and_the_trade_stays_open_and_smaller()
    {
        await _bench.DisposeAsync();
        _bench = await TraderBench.Start(entryWait: TimeSpan.FromSeconds(1.5));
        await Allow(300m);
        await _bench.Worker();
        Trade trade = await OpenBtc();
        _bench.Main.Answer("order-create", Enumerable.Repeat(new ExchangeAnswer(ExchangeAnswerKind.Temporary, "10016", "Server error"), 100).ToArray());

        Trade written = await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 100m));
        TradeOrder add = await AddEnded(trade.Id);

        Trade read = await _bench.Read(trade.Id);
        Assert.Multiple(() =>
        {
            Assert.That((add.Status, add.Refusal), Is.EqualTo((TradeOrderStatus.Cancelled, (string?)"добавка не ушла вовремя")));
            Assert.That(add.Attempts, Is.GreaterThan(0));
            Assert.That(written.TotalAmount, Is.EqualTo(200m));
            Assert.That((read.State, read.Numbers.Held, read.TotalAmount), Is.EqualTo((TradeState.Open, 0.001m, 100m)));
        });
    }

    // Spec trade-risk «Добавка в минусе стоп не двигает».
    [Test]
    public async Task An_add_in_the_loss_keeps_the_base_and_the_stop_and_asks_Bybit_for_no_stop()
    {
        await _bench.Worker();
        Trade trade = await OpenBtc();
        _bench.Bybit.Price(Btc, 98500m);
        int stops = _bench.CallsOf("trading-stop");

        await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 98.5m));
        Trade added = await AddSettled(trade.Id);
        await Task.Delay(TimeSpan.FromMilliseconds(300));

        Assert.Multiple(() =>
        {
            Assert.That(added.Numbers.EntryPrice, Is.EqualTo(99250m));
            Assert.That((added.LimitBase, added.Stop, added.StopSource), Is.EqualTo((100000m, 97000m, StopSource.Limit)));
            Assert.That(_bench.CallsOf("trading-stop"), Is.EqualTo(stops));
        });
    }

    // Spec trade-risk «Стоп руками».
    [Test]
    public async Task An_add_keeps_a_stop_set_by_hand_and_asks_Bybit_for_no_stop()
    {
        await _bench.Worker();
        Trade trade = await OpenBtc();
        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 96000m));
        await Poll.Until("the stop by hand is at Bybit", () => Task.FromResult(_bench.Bybit.PositionOf(TradeBench.MainKey, Btc)!.Stop == 96000m));
        await Poll.Until("the stop by hand is sent", async () => !(await _bench.Read(trade.Id)).StopMoved);
        _bench.Bybit.Price(Btc, 105000m);
        int stops = _bench.CallsOf("trading-stop");

        await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 105m));
        Trade added = await AddSettled(trade.Id);
        await Task.Delay(TimeSpan.FromMilliseconds(300));

        Assert.Multiple(() =>
        {
            Assert.That((added.Stop, added.StopSource, added.LimitBase), Is.EqualTo((96000m, StopSource.Hand, 102500m)));
            Assert.That(_bench.CallsOf("trading-stop"), Is.EqualTo(stops));
            Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Btc)!.Stop, Is.EqualTo(96000m));
        });
    }

    // Design.md, decision 4: without the rules of the pair the stop after the add is counted on a later pass.
    [Test]
    public async Task Without_the_rules_of_the_pair_the_stop_after_the_add_waits_for_them()
    {
        await _bench.Worker();
        Trade trade = await OpenBtc();
        _bench.Bybit.Price(Btc, 105000m);
        await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 105m));
        _bench.Bybit.RulesHidden.Add(Btc);

        await Poll.Until("the add filled", async () => (await _bench.Read(trade.Id)).Numbers.Held == 0.002m);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        TradeOrder waiting = (await _bench.Orders(trade.Id)).Single(order => order.Purpose == TradeOrderPurpose.Add);
        Assert.That((waiting.AddSettled, (await _bench.Read(trade.Id)).Stop), Is.EqualTo((false, 97000m)));

        _bench.Bybit.RulesHidden.Remove(Btc);
        Trade added = await AddSettled(trade.Id);

        Assert.That(added.Stop, Is.EqualTo(99425m));
        await Poll.Until("the stop after the add is at Bybit", () => Task.FromResult(_bench.Bybit.PositionOf(TradeBench.MainKey, Btc)!.Stop == 99425m));
    }

    // design.md, «Решения при реализации», 7: the book fills half of an add of 200 USDT and cancels the rest; the add is
    // filled for what it got and the trade counts only that half in its amount.
    [Test]
    public async Task An_add_filled_in_part_counts_only_the_part_in_the_amount_of_the_trade()
    {
        await _bench.Worker();
        Trade trade = await OpenBtc();
        _bench.Main.PartialOpen = 0.5m;

        await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 200m));
        Trade added = await AddSettled(trade.Id);

        TradeOrder add = (await _bench.Orders(trade.Id)).Single(order => order.Purpose == TradeOrderPurpose.Add);
        Assert.That((add.Quantity, add.Filled, add.Price), Is.EqualTo((0.002m, (decimal?)0.001m, (decimal?)100000m)));
        Assert.That((added.Numbers.Held, added.AddedAmount, added.TotalAmount), Is.EqualTo((0.002m, 100m, 200m)));
    }

    // Review of the main session: Bybit tells the add filled whole while only half of its fills came; the stop and the plan
    // wait for the rest, then count from the mean of all of it.
    [Test]
    public async Task An_add_told_filled_before_all_its_fills_is_settled_only_once_they_came()
    {
        await _bench.Worker(trading: WorkerHost.Trading(closeWait: "00:00:05"));
        Trade trade = await OpenBtc();
        await Allow(400m);
        _bench.Bybit.Price(Btc, 105000m);
        _bench.Main.SplitEntry = 0.5m;

        await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 210m));
        await Poll.Until("the add is told filled with half of its fills", async () =>
            (await _bench.Orders(trade.Id)).Single(order => order.Purpose == TradeOrderPurpose.Add) is { Status: TradeOrderStatus.Filled, Filled: 0.001m });
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        TradeOrder waiting = (await _bench.Orders(trade.Id)).Single(order => order.Purpose == TradeOrderPurpose.Add);
        Trade read = await _bench.Read(trade.Id);
        Assert.That((waiting.AddSettled, read.LimitBase, read.Stop, read.State), Is.EqualTo((false, 100000m, 97000m, TradeState.Open)));

        _bench.Bybit.Release(TradeBench.MainKey);
        Trade added = await AddSettled(trade.Id);

        Assert.Multiple(() =>
        {
            Assert.That((added.Numbers.Held, added.TotalAmount, added.State), Is.EqualTo((0.003m, 310m, TradeState.Open)));
            Assert.That(added.LimitBase, Is.EqualTo(added.Numbers.EntryPrice));
            Assert.That(added.Stop, Is.GreaterThan(99425m), "the stop counts from the mean of the whole add");
        });
    }

    // Review of the main session: the answer of the add is lost and the history of Bybit lags behind its position; the add
    // given up past the wait is found by the position grown by it, and is led on, not cancelled.
    [Test]
    public async Task An_add_given_up_while_the_history_lags_is_found_by_the_position_and_led_on()
    {
        await _bench.DisposeAsync();
        _bench = await TraderBench.Start(entryWait: TimeSpan.FromSeconds(1));
        await _bench.Worker(trading: WorkerHost.Trading(backoff: "00:00:30", control: "00:10:00"));
        Trade trade = await OpenBtc();
        _bench.Main.Silent = 4;
        _bench.Main.HistoryLags = true;
        _bench.Main.Answer("order-create", new ExchangeAnswer(ExchangeAnswerKind.Temporary, "lost"));

        await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 100m));
        await Poll.Until("the add was tried", () => Task.FromResult(_bench.CallsOf("order-create") == 2));
        _bench.Bybit.HideFills(TradeBench.MainKey, Btc, TradeSide.Long);
        await Poll.Until("the add is led on as sent", async () =>
            (await _bench.Orders(trade.Id)).Single(order => order.Purpose == TradeOrderPurpose.Add).Status == TradeOrderStatus.Sent);
        await Task.Delay(TimeSpan.FromSeconds(1.5));

        TradeOrder add = (await _bench.Orders(trade.Id)).Single(order => order.Purpose == TradeOrderPurpose.Add);
        Trade read = await _bench.Read(trade.Id);
        Assert.Multiple(() =>
        {
            Assert.That(add.Status, Is.EqualTo(TradeOrderStatus.Sent), "not cancelled");
            Assert.That((read.State, read.TotalAmount), Is.EqualTo((TradeState.Open, 200m)));
        });
    }

    // A long of 0.001 BTCUSDT for 100 USDT entered at 100000 with the stop by the limit at 97000; the trade may grow to 300 USDT.
    private async Task<Trade> OpenBtc()
    {
        await Allow(300m);
        Trade trade = await _bench.Enter(await _bench.Idea(Btc, EntrySide.Long, 100000, null, 110000), amount: 100m);
        Trade open = await _bench.Until(trade.Id, TradeState.Open);
        await Poll.Until("the entry ended", async () => (await _bench.Orders(trade.Id)).Single(order => order.Number == 1).Status == TradeOrderStatus.Filled);
        return open;
    }

    private async Task Allow(decimal maxAmount)
    {
        ITradeSettingsRepository settings = _bench.Api.Services.GetRequiredService<ITradeSettingsRepository>();
        await settings.SaveAsync((await settings.GetAsync(CancellationToken.None)) with { MaxAmount = maxAmount }, CancellationToken.None);
    }

    // Waits until the add of the trade is settled and gives the trade.
    private async Task<Trade> AddSettled(Guid trade)
    {
        await Poll.Until("the add is settled", async () => (await _bench.Orders(trade)).Any(order => order is { Purpose: TradeOrderPurpose.Add, AddSettled: true, Status: TradeOrderStatus.Filled }));
        return await _bench.Read(trade);
    }

    // Waits until the add of the trade ended and gives it.
    private async Task<TradeOrder> AddEnded(Guid trade)
    {
        await Poll.Until("the add ended", async () => (await _bench.Orders(trade)).Any(order => order is { Purpose: TradeOrderPurpose.Add, AddSettled: true }));
        return (await _bench.Orders(trade)).Single(order => order.Purpose == TradeOrderPurpose.Add);
    }
}
