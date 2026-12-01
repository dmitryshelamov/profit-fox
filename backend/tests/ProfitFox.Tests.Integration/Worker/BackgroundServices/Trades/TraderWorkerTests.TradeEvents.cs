using ProfitFox.Application.Queries.Filters;
using ProfitFox.Application.Queries.Trades;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Integration.Exchange;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Trades;

/// <summary>
///     Change add-trade-events, task 6.2 (spec idea-trades «Лента событий сделки», «Итоги ленты событий»): a trade the trading
///     Worker leads on <see cref="FakeBybit" /> — entered, a level filled, the rest closed by the stop — gives the feed of the
///     scenario «Закрытая сделка с рубежом» with the moments every path of the Worker wrote, and its totals are the numbers of
///     the trade and of its row of «Закрытые».
/// </summary>
public sealed partial class TraderWorkerTests
{
    [Test]
    public async Task A_trade_with_a_level_closed_by_the_stop_gives_the_feed_of_the_scenario_and_its_totals()
    {
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters);
        await LevelsSent(trade.Id, 2);
        _bench.Bybit.Price(Pair, 100.50m);
        await Poll.Until("the order of the level is filled", async () => (await Levels(trade.Id))[0].Status == TradeOrderStatus.Filled);
        _bench.Bybit.Price(Pair, 97.90m);
        await _bench.Until(trade.Id, TradeState.Closed);
        await Poll.Until("the other level is cancelled", async () => (await AllLevels(trade.Id)).All(order => order.Status != TradeOrderStatus.Sent));

        TradeEventFeed feed = await _bench.Sender.Send(new GetTradeEventsQuery(trade.Id));

        Trade closed = await _bench.Read(trade.Id);
        TradeListItem listed = (await _bench.Sender.Send(new GetTradesQuery(false, new ListRequest(null, null, null, null)))).Page.Items.Single(item => item.Trade.Id == trade.Id);
        TradeEvent[] fills = [.. feed.Events.Where(row => row.Kind == TradeEventKind.Fill)];
        Assert.Multiple(() =>
        {
            Assert.That(feed.Events[0].Kind, Is.EqualTo(TradeEventKind.Click));
            Assert.That(feed.Events.Single(row => row.Kind == TradeEventKind.Closed).CloseReason, Is.EqualTo(TradeCloseReason.Stop));
            Assert.That(fills.Select(row => (row.Fill!.Kind, row.Fill.Reason)), Is.EqualTo(new (FillKind, TradeCloseReason?)[]
            {
                (FillKind.Entry, null), (FillKind.Exit, TradeCloseReason.Milestone), (FillKind.Exit, TradeCloseReason.Stop)
            }));
            // Every order the Worker sent was written and taken; the level filled gives no row of its end, the other its cancel.
            foreach (int number in new[] { 1, 2, 3 })
            {
                Assert.That(Kinds(feed, number).Take(2), Is.EqualTo(new[] { TradeEventKind.OrderWritten, TradeEventKind.OrderAccepted }), $"order {number}");
            }

            Assert.That(Kinds(feed, 2), Has.None.EqualTo(TradeEventKind.OrderCancelled).And.None.EqualTo(TradeEventKind.OrderRejected));
            Assert.That(Kinds(feed, 3).Last(), Is.EqualTo(TradeEventKind.OrderCancelled));
            Assert.That(feed.Events, Has.None.Matches<TradeEvent>(row => row.Kind == TradeEventKind.OrderState), "every order has its moments");
            // The rows go by the whole second, then by the stage: the fill of the entry under the take of its order.
            Assert.That(feed.Events.Select(row => row.At.ToUnixTimeSeconds()), Is.Ordered);
            Assert.That(
                feed.Events.ToList().FindIndex(row => row.Kind == TradeEventKind.OrderAccepted && row.Order!.Number == 1),
                Is.LessThan(feed.Events.ToList().FindIndex(row => row.Kind == TradeEventKind.Fill && row.Fill!.Kind == FillKind.Entry)));
            Assert.That((feed.Fees, feed.Funding), Is.EqualTo((closed.Numbers.Fees, closed.Numbers.Funding)), "the totals are the numbers of the window");
            Assert.That((feed.Fees, feed.Funding), Is.EqualTo((listed.Trade.Numbers.Fees, listed.Trade.Numbers.Funding)), "and of the row of «Закрытые»");
        });
    }

    private static TradeEventKind[] Kinds(TradeEventFeed feed, int number)
    {
        return [.. feed.Events.Where(row => row.Order?.Number == number).Select(row => row.Kind)];
    }
}
