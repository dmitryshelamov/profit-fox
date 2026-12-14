using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Tests.Shared.Calendars;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Shares;

/// <summary>
///     Change edit-share-trade-stop-and-end, tasks 3.1–3.3 (design.md, decisions 2 and 3; spec trade-risk «Стоп-заявка сделки
///     стоит у брокера», «Стоп сделки по акции за ценой»): a stop-loss whose price is not the stop of the trade is cancelled at
///     the broker and, once the broker answered, placed anew — nearer or farther, in any session —, never two stop-losses of
///     the trade at once; a new stop the price has already passed closes the trade by the market and the stop-loss it had
///     stays until the close.
/// </summary>
[NonParallelizable]
public sealed class ShareStopMoveTests
{
    // Spec «Стоп сделки сменили» (farther), idea-trades «Стоп дальше у акции».
    [Test]
    public async Task A_farther_stop_of_the_trade_cancels_the_stop_loss_and_then_places_it_anew()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open();
        string before = StopLoss(bench).StopOrderId;
        int calls = bench.Broker.Calls.Count;

        await SetStop(trade, 297.00m);
        await bench.Pass();

        BrokerStopOrder placed = StopLoss(bench);
        List<string> pass = bench.Broker.Calls[calls..];
        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.Multiple(() =>
        {
            Assert.That((placed.StopOrderId == before, placed.Lots, placed.StopPrice), Is.EqualTo((false, 3L, 297.00m)));
            Assert.That(bench.Broker.AllStops().Single(order => order.StopOrderId == before).State, Is.EqualTo(BrokerStopState.Cancelled));
            Assert.That(pass.IndexOf(nameof(bench.Broker.CancelStopOrderAsync)), Is.LessThan(pass.IndexOf(nameof(bench.Broker.PostStopOrderAsync))).And.Not.Negative);
            Assert.That(bench.Broker.MostStopLosses, Is.EqualTo(1), "never two stop-losses of the trade at once");
            Assert.That(bench.Broker.Stops(true).Count(order => order.Kind == BrokerStopKind.TakeProfit), Is.EqualTo(1), "the target stays");
            Assert.That((read.State, read.StopMoved, read.StopFailures), Is.EqualTo((TradeState.Open, false, 0)), "the stop is at the broker");
        });
    }

    // Spec «Стоп сделки сменили» (nearer), idea-trades «Стоп ближе у акции».
    [Test]
    public async Task A_nearer_stop_of_the_trade_cancels_the_stop_loss_and_then_places_it_anew()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open();

        await SetStop(trade, 300.00m);
        await bench.Pass();

        Assert.That((StopLoss(bench).Lots, StopLoss(bench).StopPrice), Is.EqualTo((3L, 300.00m)));
        Assert.That(bench.Broker.MostStopLosses, Is.EqualTo(1));
    }

    // Spec «Брокер не снял прежний стоп».
    [Test]
    public async Task While_the_broker_does_not_answer_the_cancel_no_new_stop_loss_is_placed_and_the_cancel_is_repeated()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open();
        string before = StopLoss(bench).StopOrderId;
        int posts = bench.Broker.Calls.Count(call => call == nameof(bench.Broker.PostStopOrderAsync));
        bench.Broker.SilentCancels = 1;

        await SetStop(trade, 300.00m);
        await bench.Pass();
        BrokerStopOrder waiting = StopLoss(bench);
        int postsWaiting = bench.Broker.Calls.Count(call => call == nameof(bench.Broker.PostStopOrderAsync));
        await bench.After(TimeSpan.FromSeconds(1));

        Assert.Multiple(() =>
        {
            Assert.That((waiting.StopOrderId, waiting.StopPrice), Is.EqualTo((before, 298.00m)), "the stop-loss before stays");
            Assert.That(postsWaiting, Is.EqualTo(posts), "nothing is placed while the cancel is not answered");
            Assert.That(StopLoss(bench).StopPrice, Is.EqualTo(300.00m), "the next pass cancels it and places the new one");
            Assert.That(bench.Broker.MostStopLosses, Is.EqualTo(1));
        });
    }

    // Spec «Цена прошла новый стоп».
    [Test]
    public async Task A_new_stop_the_price_has_passed_closes_the_trade_by_the_stop_without_cancelling_the_stop_loss_for_it()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open();
        string before = StopLoss(bench).StopOrderId;
        await bench.After(TimeSpan.FromSeconds(6));
        bench.Broker.Tick(ShareTraderBench.Uid, 299.50m);

        await SetStop(trade, 300.00m);
        await bench.Pass(3);

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.Multiple(() =>
        {
            Assert.That((read.State, read.CloseReason), Is.EqualTo((TradeState.Closed, (TradeCloseReason?)TradeCloseReason.Stop)));
            Assert.That(bench.Broker.AllStops().Where(order => order.Kind == BrokerStopKind.StopLoss).Select(order => order.StopPrice), Has.None.EqualTo(300.00m), "no stop-loss goes at a price passed");
            Assert.That(bench.Broker.AllStops().Single(order => order.StopOrderId == before).State, Is.EqualTo(BrokerStopState.Cancelled), "cancelled by the close, after the trading was checked");
            Assert.That(bench.Broker.Orders().Count, Is.EqualTo(2), "the entry and the close");
        });
    }

    // Spec «Стоп сделки по акции за ценой»: a stop of the limit passed closes «по пределу потери».
    [Test]
    public async Task A_stop_of_the_limit_the_price_has_passed_closes_the_trade_by_the_limit_of_the_loss()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open();
        await SetStop(trade, 297.00m);
        await bench.Pass();
        bench.Broker.Tick(ShareTraderBench.Uid, 303.00m);

        // The limit 1 % of the click 306.70 is 303.633, on the step toward the price 303.64.
        await ShareTraderBench.Trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Trade.DropHandStop(1m, 0.01m);
            return true;
        }, null, CancellationToken.None);
        await bench.Pass(3);

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.CloseReason, read.Stop), Is.EqualTo((TradeState.Closed, (TradeCloseReason?)TradeCloseReason.LossLimit, 303.64m)));
    }

    // Spec «Цена прошла новый стоп вечером».
    [Test]
    public async Task In_the_evening_a_new_stop_the_price_has_passed_closes_at_the_open_and_the_stop_loss_stays_until_then()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        // An idea of ten hours: at 20:30 its end has not come.
        Trade trade = await bench.Open(after: TimeSpan.FromHours(10));
        string before = StopLoss(bench).StopOrderId;
        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 1, 20, 30));
        bench.Broker.Tick(ShareTraderBench.Uid, 299.50m);

        await SetStop(trade, 300.00m);
        await bench.Pass(2);

        TradeBook waiting = await ShareTraderBench.Book(trade.Id);
        TradeOrder close = waiting.Orders.Single(order => order.Purpose == TradeOrderPurpose.Close);
        Assert.Multiple(() =>
        {
            Assert.That((waiting.Trade.State, close.Reason, close.Status), Is.EqualTo((TradeState.Closing, (TradeCloseReason?)TradeCloseReason.Stop, TradeOrderStatus.Pending)));
            Assert.That(close.NextAttemptAt, Is.EqualTo(MoexDays.Msk(2026, 12, 2, 10)));
            Assert.That(StopLoss(bench).StopOrderId, Is.EqualTo(before), "the stop-loss before stays at the broker");
            Assert.That(bench.Broker.AllStops().Where(order => order.Kind == BrokerStopKind.StopLoss).Select(order => order.StopPrice), Has.None.EqualTo(300.00m));
        });
    }

    // Spec idea-trades «Стоп меняют вечером»: task 3.3.
    [Test]
    public async Task In_the_evening_a_new_stop_moves_the_stop_loss_in_the_same_pass()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        // An idea of ten hours: at 20:30 its end has not come.
        Trade trade = await bench.Open(after: TimeSpan.FromHours(10));
        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 1, 20, 30));
        await bench.Pass();

        await SetStop(trade, 300.00m);
        await bench.Pass();

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((StopLoss(bench).Lots, StopLoss(bench).StopPrice), Is.EqualTo((3L, 300.00m)));
        Assert.That((read.State, read.StopMoved), Is.EqualTo((TradeState.Open, false)));
        Assert.That(bench.Broker.MostStopLosses, Is.EqualTo(1));
    }

    private static BrokerStopOrder StopLoss(ShareTraderBench bench)
    {
        return bench.Broker.Stops(true).Single(order => order.Kind == BrokerStopKind.StopLoss);
    }

    // «Сохранить стоп» as the command writes it: the stop by hand on the step of the share.
    private static async Task SetStop(Trade trade, decimal stop)
    {
        await ShareTraderBench.Trades.ChangeAsync(trade.Id, null, book => book.Trade.SetHandStop(stop, 0.01m), null, CancellationToken.None);
    }
}
