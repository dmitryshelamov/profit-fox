using Dapper;

using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using ProfitFox.Application.Commands.Trades.MoveTradeEnd;
using ProfitFox.Application.Commands.Trades.OpenManualTrade;
using ProfitFox.Application.Commands.Trades.OpenTrade;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Tests.Integration.Application.Commands.Trades;

/// <summary>
///     Change add-trade-window, task 3.1 (design.md, decision 3; spec idea-trades «Смена срока сделки», «Уровни сделки»):
///     the end of an open trade moves earlier or later than the end of its idea, not nearer than a minute; the trade in any
///     other state refuses with the text for the owner; the same end is taken and writes nothing; nothing else of the trade,
///     its orders or its idea changes, and nothing goes to Bybit.
/// </summary>
[NonParallelizable]
public sealed class MoveTradeEndTests
{
    private const string Near = "Срок ближе минуты: закройте сделку кнопкой „Закрыть по рынку“.";

    private TradeBench _bench = null!;
    private ITradeRepository _trades = null!;

    [SetUp]
    public async Task Start()
    {
        _bench = await TradeBench.Start();
        _trades = _bench.Services.GetRequiredService<ITradeRepository>();
    }

    [TearDown]
    public async Task Stop()
    {
        await _bench.DisposeAsync();
    }

    // Spec «Срок позже срока идеи», «Срок идеи остаётся».
    [Test]
    public async Task An_end_later_than_the_end_of_the_idea_is_taken_and_nothing_else_changes()
    {
        (Idea idea, Trade trade) = await Opened();
        TradeBook before = (await _trades.ChangeAsync(trade.Id, null, _ => false, null, CancellationToken.None))!;
        int calls = _bench.Bybit.Calls.Count;
        DateTimeOffset later = Second(idea.Until!.Value.AddHours(2));

        Trade moved = await _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, later));

        TradeBook after = (await _trades.ChangeAsync(trade.Id, null, _ => false, null, CancellationToken.None))!;
        Idea journal = (await _bench.Services.GetRequiredService<IIdeaRepository>().FindAsync(idea.Id, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That((moved.Until, moved.IdeaUntil, moved.State), Is.EqualTo((later, idea.Until, TradeState.Open)));
            Assert.That((after.Trade.Until, after.Trade.IdeaUntil, after.Trade.State), Is.EqualTo((later, idea.Until, TradeState.Open)));
            Assert.That((after.Trade.Stop, after.Trade.ActiveStop, after.Trade.Target, after.Trade.Amount, after.Trade.Quantity, after.Trade.Numbers.Held),
                Is.EqualTo((before.Trade.Stop, before.Trade.ActiveStop, before.Trade.Target, before.Trade.Amount, before.Trade.Quantity, before.Trade.Numbers.Held)));
            Assert.That(after.Orders, Is.EqualTo(before.Orders));
            Assert.That((journal.Until, journal.State), Is.EqualTo((idea.Until, idea.State)));
            Assert.That(_bench.Bybit.Calls, Has.Count.EqualTo(calls), "the end does not go to Bybit");
        });
    }

    // Spec «Срок раньше срока идеи».
    [Test]
    public async Task An_end_earlier_than_the_end_of_the_idea_is_taken()
    {
        (Idea idea, Trade trade) = await Opened();
        DateTimeOffset earlier = Second(idea.Until!.Value.AddMinutes(-15));

        Trade moved = await _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, earlier));

        Assert.That((moved.Until, moved.IdeaUntil), Is.EqualTo((earlier, idea.Until)));
        Assert.That((await _trades.FindAsync(trade.Id, CancellationToken.None))!.Until, Is.EqualTo(earlier));
    }

    // Spec «Срок на следующий день»: no upper bound.
    [Test]
    public async Task An_end_on_the_next_day_is_taken()
    {
        (_, Trade trade) = await Opened();
        DateTimeOffset tomorrow = Second(DateTimeOffset.UtcNow.AddDays(1).AddHours(5));

        Trade moved = await _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, tomorrow));

        Assert.That(moved.Until, Is.EqualTo(tomorrow));
    }

    // Spec «Срок ближе минуты».
    [Test]
    public async Task An_end_nearer_than_a_minute_is_refused_and_the_end_stays()
    {
        (Idea idea, Trade trade) = await Opened();

        TradeConflictException refusal = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, DateTimeOffset.UtcNow.AddSeconds(30))))!;

        Assert.That(refusal.Message, Is.EqualTo(Near));
        Assert.That((await _trades.FindAsync(trade.Id, CancellationToken.None))!.Until, Is.EqualTo(idea.Until));
    }

    // Spec «Срок в прошлом»: refused, and the trade is not closed by it.
    [Test]
    public async Task An_end_in_the_past_is_refused_the_end_stays_and_no_close_is_written()
    {
        (Idea idea, Trade trade) = await Opened();

        TradeConflictException refusal = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, DateTimeOffset.UtcNow.AddMinutes(-30))))!;

        TradeBook book = (await _trades.ChangeAsync(trade.Id, null, _ => false, null, CancellationToken.None))!;
        Assert.That(refusal.Message, Is.EqualTo(Near));
        Assert.That((book.Trade.Until, book.Trade.State), Is.EqualTo((idea.Until, TradeState.Open)));
        Assert.That(book.Orders.Where(order => order.Purpose == TradeOrderPurpose.Close), Is.Empty);
    }

    // Spec «Сделка уже закрывается»: the close order goes on.
    [Test]
    public async Task A_closing_trade_refuses_and_its_close_order_stays()
    {
        (Idea idea, Trade trade) = await Opened();
        await _trades.ChangeAsync(trade.Id, null, book => TradeEventHandler.AddClose(book, TradeCloseReason.Manual, DateTimeOffset.UtcNow), null, CancellationToken.None);
        TradeBook before = (await _trades.ChangeAsync(trade.Id, null, _ => false, null, CancellationToken.None))!;

        TradeConflictException refusal = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, idea.Until!.Value.AddHours(2))))!;

        TradeBook after = (await _trades.ChangeAsync(trade.Id, null, _ => false, null, CancellationToken.None))!;
        Assert.That(refusal.Message, Is.EqualTo("Сделка уже закрывается."));
        Assert.That((after.Trade.State, after.Trade.Until), Is.EqualTo((TradeState.Closing, idea.Until)));
        Assert.That(after.Orders, Is.EqualTo(before.Orders));
    }

    // Spec «Сделка ещё ждёт входа».
    [Test]
    public async Task A_trade_waiting_for_its_entry_refuses()
    {
        Idea idea = await _bench.Idea(left: TimeSpan.FromMinutes(30));
        Trade trade = await _bench.Sender.Send(new OpenTradeCommand(idea.Id, null, null));

        TradeConflictException refusal = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, idea.Until!.Value.AddHours(2))))!;

        Assert.That(refusal.Message, Is.EqualTo("Срок меняется только у открытой сделки: эта ещё ждёт входа."));
        Assert.That((await _trades.FindAsync(trade.Id, CancellationToken.None))!.Until, Is.EqualTo(idea.Until));
    }

    // Spec «Закрытая сделка»: a closed and a cancelled trade.
    [Test]
    public async Task A_closed_or_cancelled_trade_refuses()
    {
        (Idea idea, Trade closed) = await Opened();
        await _trades.ChangeAsync(closed.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("x1", book.Trade.Id, TradeSide.Short, 245.54m, 0.4m, 0.05m, FillKind.Exit, TradeCloseReason.Target, DateTimeOffset.UtcNow));
            book.Trade.Apply(book.Fills);
            return true;
        }, ["x1"], CancellationToken.None);
        Idea other = await _bench.Idea("XRPUSDT", entry: 1.4126, stop: 1.38, target: 1.45, left: TimeSpan.FromMinutes(30));
        Trade cancelled = await _bench.Sender.Send(new OpenTradeCommand(other.Id, null, null));
        await _trades.ChangeAsync(cancelled.Id, null, book =>
        {
            book.Trade.Cancel("вход не ушёл вовремя", DateTimeOffset.UtcNow);
            return true;
        }, null, CancellationToken.None);

        Assert.Multiple(() =>
        {
            foreach (Trade trade in new[] { closed, cancelled })
            {
                TradeConflictException refusal = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, idea.Until!.Value.AddHours(2))))!;
                Assert.That(refusal.Message, Is.EqualTo("Сделка уже закрыта."));
            }
        });
        Assert.That((await _trades.FindAsync(closed.Id, CancellationToken.None))!.State, Is.EqualTo(TradeState.Closed));
    }

    [Test]
    public async Task A_trade_in_error_refuses()
    {
        (Idea idea, Trade trade) = await Opened();
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Trade.Fail("позиция на бирже больше сделки");
            return true;
        }, null, CancellationToken.None);

        TradeConflictException refusal = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, idea.Until!.Value.AddHours(2))))!;

        Assert.That(refusal.Message, Is.EqualTo("Сделка в „Ошибке“: срок не меняется."));
    }

    [Test]
    public void A_trade_that_is_not_there_is_not_found()
    {
        Assert.ThrowsAsync<KeyNotFoundException>(() => _bench.Sender.Send(new MoveTradeEndCommand(Guid.NewGuid(), DateTimeOffset.UtcNow.AddHours(2))));
    }

    // Design.md, decision 3: the end that is already there is taken and writes nothing.
    [Test]
    public async Task The_same_end_is_taken_and_writes_nothing()
    {
        (_, Trade trade) = await Opened();
        DateTimeOffset end = Second(DateTimeOffset.UtcNow.AddHours(2));
        await _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, end));
        string version = await RowVersion(trade.Id);

        Trade same = await _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, end.AddMilliseconds(400)));

        Assert.That(same.Until, Is.EqualTo(end));
        Assert.That(await RowVersion(trade.Id), Is.EqualTo(version));
    }

    // An open trade by an idea that ends in 30 minutes: its entry filled.
    private async Task<(Idea Idea, Trade Trade)> Opened()
    {
        Idea idea = await _bench.Idea(left: TimeSpan.FromMinutes(30));
        Trade trade = await _bench.Sender.Send(new OpenTradeCommand(idea.Id, null, null));
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("e1", book.Trade.Id, TradeSide.Long, 237.40m, 0.4m, 0.05m, FillKind.Entry, null, DateTimeOffset.UtcNow));
            book.Trade.Apply(book.Fills);
            return true;
        }, ["e1"], CancellationToken.None);
        return (idea, trade);
    }

    private static async Task<string> RowVersion(Guid id)
    {
        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<string>("SELECT xmin::text FROM trades WHERE id = @Id", new { Id = id }) ?? "";
    }

    // Change add-manual-trades, task 4.3 (design.md, decision 4; spec manual-trades «Срок в окне ручной сделки»).

    // Spec «Задать срок».
    [Test]
    public async Task A_trade_by_hand_without_an_end_gets_one()
    {
        Trade trade = await OpenedByHand(null);
        DateTimeOffset end = Second(DateTimeOffset.UtcNow.AddDays(1));

        Trade moved = await _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, end));

        Assert.That((moved.Until, (await _trades.FindAsync(trade.Id, CancellationToken.None))!.Until), Is.EqualTo(((DateTimeOffset?)end, (DateTimeOffset?)end)));
    }

    // Spec «Убрать срок».
    [Test]
    public async Task The_end_of_a_trade_by_hand_is_taken_away_and_a_trade_without_one_stays_so()
    {
        Trade trade = await OpenedByHand(DateTimeOffset.UtcNow.AddHours(4));

        Trade cleared = await _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, null, Clear: true));
        Trade again = await _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, null, Clear: true));

        Assert.That((cleared.Until, again.Until, (await _trades.FindAsync(trade.Id, CancellationToken.None))!.Until), Is.EqualTo(((DateTimeOffset?)null, (DateTimeOffset?)null, (DateTimeOffset?)null)));
        Assert.That(TradeEventHandler.AddTimeClose((await _trades.ChangeAsync(trade.Id, null, _ => false, null, CancellationToken.None))!, DateTimeOffset.UtcNow.AddHours(5)), Is.False);
    }

    // Spec «Сделка по идее»: its end is not taken away; an end both given and taken away is not a request.
    [Test]
    public async Task The_end_of_a_trade_by_an_idea_is_not_taken_away_and_both_at_once_are_refused()
    {
        (Idea idea, Trade trade) = await Opened();

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, null, Clear: true)));
        Assert.ThrowsAsync<TradeRequestException>(() => _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, DateTimeOffset.UtcNow.AddDays(1), Clear: true)));

        Assert.That(refused!.Message, Is.EqualTo("Срок сделки по идее убрать нельзя."));
        Assert.That((await _trades.FindAsync(trade.Id, CancellationToken.None))!.Until, Is.EqualTo(idea.Until));
    }

    // A long of SOLUSDT by hand, open, with the end given or none.
    private async Task<Trade> OpenedByHand(DateTimeOffset? until)
    {
        Trade trade = await _bench.Sender.Send(new OpenManualTradeCommand("SOLUSDT", TradeSide.Long, null, 100m, null, null, until));
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("e1", book.Trade.Id, TradeSide.Long, 237.40m, book.Trade.Quantity, 0.05m, FillKind.Entry, null, DateTimeOffset.UtcNow));
            book.Trade.Apply(book.Fills);
            return true;
        }, ["e1"], CancellationToken.None);
        return (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
    }

    private static DateTimeOffset Second(DateTimeOffset moment)
    {
        return moment.AddTicks(-(moment.Ticks % TimeSpan.TicksPerSecond));
    }
}
