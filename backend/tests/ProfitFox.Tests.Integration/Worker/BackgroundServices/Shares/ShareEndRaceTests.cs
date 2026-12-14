using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Shares;

/// <summary>
///     Review of change edit-share-trade-stop-and-end, round 1 (design.md, decision 4): the end of a trade on a share is decided
///     on the book the pass read, so «Сохранить срок» between that read and the write of the close must not be closed «по
///     сроку» — under the lock of the trade the close by the end is written only while the end is still due.
/// </summary>
[NonParallelizable]
public sealed class ShareEndRaceTests
{
    [Test]
    public async Task An_end_moved_between_the_read_of_the_pass_and_its_write_does_not_close_the_trade()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open(after: TimeSpan.FromHours(1), ideaAgo: TimeSpan.FromMinutes(10));
        bench.Time.Advance(TimeSpan.FromMinutes(55));
        IReadOnlyList<TradeBook> read = await ShareTraderBench.Trades.HoldingAsync(MarketExchange.TInvest, CancellationToken.None);
        Assert.That(read.Single().Trade.TradingDuration, Is.EqualTo(TimeSpan.FromHours(1)), "the pass reads the end of the idea");

        // «+1 ч» and «Сохранить срок» after the read: 2 h of trading time from the moment of the idea, about 65 min passed.
        DateTimeOffset now = bench.Time.GetUtcNow();
        Assert.That(await ShareTraderBench.Trades.ChangeAsync(trade.Id, null, book => book.Trade.MoveShareEnd(TimeSpan.FromHours(2), TimeSpan.FromMinutes(66), now.AddHours(1)), null, CancellationToken.None), Is.Not.Null);
        bench.Stale = read;
        await bench.Pass();
        bench.Stale = null;
        await bench.Pass();

        TradeBook after = await ShareTraderBench.Book(trade.Id);
        Assert.Multiple(() =>
        {
            Assert.That((after.Trade.State, after.Trade.TradingAfter), Is.EqualTo((TradeState.Open, (TimeSpan?)TimeSpan.FromHours(2))));
            Assert.That(after.Orders.Where(order => order.Purpose == TradeOrderPurpose.Close), Is.Empty, "no close by the end is written");
        });
    }

    // The re-check keeps the close by the end that is due: the same pass on a book read fresh closes it.
    [Test]
    public async Task An_end_that_is_still_due_under_the_lock_closes_the_trade_by_the_end()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open(after: TimeSpan.FromHours(1), ideaAgo: TimeSpan.FromMinutes(10));
        bench.Time.Advance(TimeSpan.FromMinutes(55));
        bench.Stale = await ShareTraderBench.Trades.HoldingAsync(MarketExchange.TInvest, CancellationToken.None);

        await bench.Pass();
        bench.Stale = null;

        TradeBook after = await ShareTraderBench.Book(trade.Id);
        Assert.That(after.Orders.Where(order => order.Purpose == TradeOrderPurpose.Close).Select(order => order.Reason), Is.EqualTo(new TradeCloseReason?[] { TradeCloseReason.Time }));
    }
}
