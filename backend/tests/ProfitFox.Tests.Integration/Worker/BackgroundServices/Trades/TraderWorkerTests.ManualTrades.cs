using Dapper;

using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using ProfitFox.Application.Commands.Trades.OpenManualTrade;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Integration.Application.Commands.Trades;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Trades;

/// <summary>
///     Change add-manual-trades, tasks 4.1 and 4.2 (design.md, decisions 3 and 4; spec manual-trades «Ручной вход со страницы
///     пары», «Цель ручной сделки», «Срок ручной сделки», «Пределы и защита ручной сделки»): the trading Worker sends the entry
///     by hand as the entry by an idea, with the stop and the target on the exchange; it closes a trade by hand by its end, also
///     one it slept through, never one without an end; the emergency stop closes a trade by hand too.
/// </summary>
public sealed partial class TraderWorkerTests
{
    // Spec «Лонг вручную», «Цель введена».
    [Test]
    public async Task A_long_by_hand_is_sent_by_the_Worker_as_a_buy_with_the_typed_stop_and_target_on_Bybit()
    {
        await _bench.Worker();

        Trade trade = await ByHand("SOLUSDT", TradeSide.Long, stop: 233.00m, target: 248.00m);
        Trade open = await _bench.Until(trade.Id, TradeState.Open);

        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "SOLUSDT"), Is.EqualTo(new Exchange.FakeBybit.Position(TradeSide.Long, 0.4m, 237.40m, 233.00m, 248.00m, 3)));
        Assert.That((open.Manual, open.StopSource, open.Until), Is.EqualTo((true, StopSource.Idea, (DateTimeOffset?)null)));
    }

    // Spec «Шорт вручную», «Цели нет»: the stop by the limit only.
    [Test]
    public async Task A_short_by_hand_without_levels_is_sent_as_a_sell_with_the_stop_by_the_limit_only()
    {
        await _bench.Worker();

        Trade trade = await ByHand("XRPUSDT", TradeSide.Short);
        await _bench.Until(trade.Id, TradeState.Open);

        Exchange.FakeBybit.Position position = _bench.Bybit.PositionOf(TradeBench.MainKey, "XRPUSDT")!;
        Assert.That((position.Side, position.Stop, position.Target), Is.EqualTo((TradeSide.Short, (decimal?)1.4549m, (decimal?)null)));
    }

    // Spec «Срок вышел».
    [Test]
    public async Task A_trade_by_hand_closes_by_the_time_at_its_end()
    {
        await _bench.Worker();
        Trade trade = await ByHand("SOLUSDT", TradeSide.Long, until: DateTimeOffset.UtcNow.AddHours(1));
        await _bench.Until(trade.Id, TradeState.Open);
        DateTimeOffset end = await MoveEnd(trade.Id, TimeSpan.FromSeconds(3));

        Trade closed = await _bench.Until(trade.Id, TradeState.Closed, TimeSpan.FromSeconds(30));

        Assert.That(closed.CloseReason, Is.EqualTo(TradeCloseReason.Time));
        Assert.That(closed.ClosedAt, Is.GreaterThanOrEqualTo(end));
    }

    // Spec «Стенд проспал срок».
    [Test]
    public async Task A_trade_by_hand_whose_end_passed_while_no_Worker_ran_closes_by_the_time_at_the_start()
    {
        WorkerHost first = await _bench.Worker("trader-1");
        Trade trade = await ByHand("SOLUSDT", TradeSide.Long, until: DateTimeOffset.UtcNow.AddHours(1));
        await _bench.Until(trade.Id, TradeState.Open);
        await _bench.Stop(first);
        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync("UPDATE trades SET until = now() - interval '20 minutes' WHERE id = @Id", new { trade.Id });
        }

        await _bench.Worker("trader-2");

        Assert.That((await _bench.Until(trade.Id, TradeState.Closed, TimeSpan.FromSeconds(30))).CloseReason, Is.EqualTo(TradeCloseReason.Time));
    }

    // Spec «Без срока»: the Worker passes and leaves it open, and no moment makes it due.
    [Test]
    public async Task A_trade_by_hand_without_an_end_is_never_closed_by_the_time()
    {
        await _bench.Worker();
        Trade trade = await ByHand("SOLUSDT", TradeSide.Long);
        await _bench.Until(trade.Id, TradeState.Open);
        await Task.Delay(TimeSpan.FromSeconds(2));

        TradeBook book = (await _bench.Trades.ChangeAsync(trade.Id, null, changed => TradeEventHandler.AddTimeClose(changed, DateTimeOffset.UtcNow.AddDays(7)), null, CancellationToken.None))!;

        Assert.That((book.Trade.State, book.Trade.Until), Is.EqualTo((TradeState.Open, (DateTimeOffset?)null)));
        Assert.That(book.Orders.Where(order => order.Purpose == TradeOrderPurpose.Close), Is.Empty);
    }

    // Spec manual-trades «Стоп-кран».
    [Test]
    public async Task The_emergency_stop_closes_a_trade_by_hand()
    {
        await _bench.Worker();
        Trade trade = await ByHand("SOLUSDT", TradeSide.Long);
        await _bench.Until(trade.Id, TradeState.Open);

        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync("INSERT INTO trade_halt (id, halted_at, loss, limit_value) VALUES (1, now(), 52.10, 50) ON CONFLICT (id) DO UPDATE SET halted_at = now()");
        }

        Assert.That((await _bench.Until(trade.Id, TradeState.Closed, TimeSpan.FromSeconds(30))).CloseReason, Is.EqualTo(TradeCloseReason.Halt));
    }

    // Review of add-manual-trades: an entry by hand given up before its send for an end nearer than the margin names the end
    // of the trade, not of an idea it never had.
    [Test]
    public async Task An_entry_by_hand_nearer_its_end_than_the_margin_is_given_up_for_the_end_of_the_trade()
    {
        await _bench.Pretend();
        Trade trade = await ByHand("SOLUSDT", TradeSide.Long, until: DateTimeOffset.UtcNow.AddMinutes(3));
        await _bench.Api.Services.GetRequiredService<ITradeSettingsRepository>().SaveAsync(TradeBench.Limits with { ExpiryMargin = TimeSpan.FromMinutes(5) }, CancellationToken.None);
        await _bench.Forget();

        await _bench.Worker();

        Assert.That((await _bench.Until(trade.Id, TradeState.Cancelled)).Reason, Is.EqualTo("вход отменён: до срока сделки меньше запаса"));
        Assert.That(_bench.CallsOf("order-create"), Is.Zero);
    }

    private Task<Trade> ByHand(string symbol, TradeSide side, decimal? stop = null, decimal? target = null, DateTimeOffset? until = null)
    {
        return _bench.Sender.Send(new OpenManualTradeCommand(symbol, side, null, 100m, stop, target, until));
    }
}
