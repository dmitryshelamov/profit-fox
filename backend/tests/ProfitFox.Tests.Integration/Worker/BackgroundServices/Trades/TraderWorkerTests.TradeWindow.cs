using Dapper;

using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using ProfitFox.Application.Commands.Trades.MoveTradeEnd;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Ideas.Enums;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Trades;

/// <summary>
///     Change add-trade-window, task 4.1 (design.md, decision 4; spec idea-trades «Закрытие по сроку», «Смена срока сделки»):
///     the trading Worker closes a trade by its own end, which the owner may move earlier or later than the end of its idea; the
///     end is checked again under the lock of the trade, so a pass that read the old end writes no close; the emergency stop
///     does not look at the end; a trade of a plan whose end was moved cancels its levels before the close, as at the end of
///     its idea.
/// </summary>
public sealed partial class TraderWorkerTests
{
    // Spec «Срок сделки позже срока идеи».
    [Test]
    public async Task A_trade_whose_end_is_later_than_the_end_of_its_idea_outlives_it_and_closes_by_the_time_at_its_end()
    {
        await _bench.Worker();
        Idea idea = await _bench.Idea(left: TimeSpan.FromSeconds(3));
        Trade trade = await _bench.Enter(idea);
        await _bench.Until(trade.Id, TradeState.Open);
        DateTimeOffset end = await MoveEnd(trade.Id, TimeSpan.FromSeconds(8));

        await Task.Delay(idea.Until!.Value - DateTimeOffset.UtcNow + TimeSpan.FromSeconds(1.5));

        Trade alive = await _bench.Read(trade.Id);
        Assert.That((alive.State, alive.Until, alive.IdeaUntil), Is.EqualTo((TradeState.Open, end, idea.Until)));
        Assert.That((await _bench.Orders(trade.Id)).Where(order => order.Purpose == TradeOrderPurpose.Close), Is.Empty);
        Trade closed = await _bench.Until(trade.Id, TradeState.Closed, TimeSpan.FromSeconds(30));
        Assert.That(closed.CloseReason, Is.EqualTo(TradeCloseReason.Time));
        Assert.That(closed.ClosedAt, Is.GreaterThanOrEqualTo(end));
    }

    // Spec «Срок сделки раньше срока идеи».
    [Test]
    public async Task A_trade_whose_end_is_earlier_than_the_end_of_its_idea_closes_by_the_time_and_the_idea_stays_open()
    {
        await _bench.Worker();
        Idea idea = await _bench.Idea(left: TimeSpan.FromHours(1));
        Trade trade = await _bench.Enter(idea);
        await _bench.Until(trade.Id, TradeState.Open);
        DateTimeOffset end = await MoveEnd(trade.Id, TimeSpan.FromSeconds(3));

        Trade closed = await _bench.Until(trade.Id, TradeState.Closed, TimeSpan.FromSeconds(30));

        Assert.That(closed.CloseReason, Is.EqualTo(TradeCloseReason.Time));
        Assert.That(closed.ClosedAt, Is.GreaterThanOrEqualTo(end));
        Assert.That(closed.ClosedAt, Is.LessThan(idea.Until!.Value));
        Idea journal = (await _bench.Api.Services.GetRequiredService<IIdeaRepository>().FindAsync(idea.Id, CancellationToken.None))!;
        Assert.That((journal.State, journal.Until), Is.EqualTo((IdeaState.Open, idea.Until)));
    }

    // Spec «Смена в последнюю секунду»: the pass read the trade with its old end, the owner moved it, and the close of the pass
    // checks the end under the lock of the trade and writes nothing.
    [Test]
    public async Task A_close_by_the_time_of_a_pass_that_read_the_old_end_writes_nothing_once_the_end_moved()
    {
        await _bench.Pretend();
        Idea idea = await _bench.Idea(left: TimeSpan.FromHours(1));
        Trade trade = await _bench.Enter(idea);
        await _bench.Trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("e1", book.Trade.Id, ProfitFox.Domain.ValueObjects.Trades.Enums.TradeSide.Long, 237.40m, 0.4m, 0.05m, FillKind.Entry, null, DateTimeOffset.UtcNow));
            book.Trade.Apply(book.Fills);
            return true;
        }, ["e1"], CancellationToken.None);
        // The pass reads the trade at the end of its idea: by what it read, the trade is due.
        DateTimeOffset pass = idea.Until!.Value;
        Trade read = (await _bench.Trades.HoldingAsync(CancellationToken.None)).Single().Trade;
        Assert.That(read.Until <= pass, Is.True);

        Trade moved = await _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, idea.Until!.Value.AddHours(2)));
        TradeBook after = (await _bench.Trades.ChangeAsync(trade.Id, null, book => TradeEventHandler.AddTimeClose(book, pass), null, CancellationToken.None))!;

        Assert.That(moved.Until, Is.GreaterThan(pass));
        Assert.That(after.Trade.State, Is.EqualTo(TradeState.Open));
        Assert.That(after.Orders.Where(order => order.Purpose == TradeOrderPurpose.Close), Is.Empty);
        TradeBook due = (await _bench.Trades.ChangeAsync(trade.Id, null, book => TradeEventHandler.AddTimeClose(book, moved.Until!.Value), null, CancellationToken.None))!;
        Assert.That(due.Trade.State, Is.EqualTo(TradeState.Closing), "at its moved end the same check writes the close");
        Assert.That(due.Orders.Single(order => order.Purpose == TradeOrderPurpose.Close).Reason, Is.EqualTo(TradeCloseReason.Time));
    }

    // The emergency stop closes a trade whose end is far: it does not look at the end.
    [Test]
    public async Task The_emergency_stop_closes_a_trade_whose_end_was_moved_far()
    {
        await _bench.Worker();
        Trade trade = await _bench.Opened();
        await MoveEnd(trade.Id, TimeSpan.FromDays(2));

        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync("INSERT INTO trade_halt (id, halted_at, loss, limit_value) VALUES (1, now(), 52.10, 50) ON CONFLICT (id) DO UPDATE SET halted_at = now()");
        }

        Assert.That((await _bench.Until(trade.Id, TradeState.Closed, TimeSpan.FromSeconds(30))).CloseReason, Is.EqualTo(TradeCloseReason.Halt));
    }

    // Spec add-profit-protection «Срок вышел» with a moved end: the levels are cancelled before the close by the time.
    [Test]
    public async Task At_its_moved_end_a_trade_of_a_plan_cancels_its_levels_and_closes_by_the_time()
    {
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters, TimeSpan.FromHours(1));
        await LevelsSent(trade.Id, 2);
        await MoveEnd(trade.Id, TimeSpan.FromSeconds(4));

        Assert.That((await _bench.Until(trade.Id, TradeState.Closed, TimeSpan.FromSeconds(30))).CloseReason, Is.EqualTo(TradeCloseReason.Time));
        AssertCancelledBeforeTheClose();
    }

    // The end of an open trade moved to <paramref name="after" /> from now, nearer than the minute the command keeps: written
    // by the method of the trade with the moment a minute and more before it, as if the owner saved it then.
    private async Task<DateTimeOffset> MoveEnd(Guid id, TimeSpan after)
    {
        DateTimeOffset end = Trade.WholeSecond(DateTimeOffset.UtcNow + after);
        TradeBook? book = await _bench.Trades.ChangeAsync(id, null, changed => changed.Trade.MoveEnd(end, end - Trade.EndMargin - TimeSpan.FromSeconds(1)), null, CancellationToken.None);
        Assert.That(book!.Trade.Until, Is.EqualTo(end));
        return end;
    }
}
