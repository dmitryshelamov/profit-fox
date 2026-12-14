using Dapper;

using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using ProfitFox.Application.Commands.Trades.AddToTrade;
using ProfitFox.Application.Commands.Trades.CloseTrade;
using ProfitFox.Application.Contracts.Trades;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Queries.Trades;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Integration.Application.Commands.Trades;
using ProfitFox.Tests.Integration.Exchange;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Trades;

/// <summary>
///     Change add-profit-protection, tasks 6.1 to 6.4 (design.md, decisions 4 to 7; spec trade-profit-protection): the trading
///     Worker leads a trade of a plan on <see cref="FakeBybit" /> — a long of 0.4 <c>TSTUSDT</c> entered at 100.00 with the
///     stop at 98.00 and the target at 103.00 —, and a trade without a plan as before.
/// </summary>
public sealed partial class TraderWorkerTests
{
    private const string Pair = "TSTUSDT";

    private static readonly ProfitPlan Breakeven = new ProfitPlan { BreakevenTrigger = 0.3m };

    private static readonly ProfitPlan TwoQuarters = new ProfitPlan { Levels = [new ProfitLevel(0.5m, 25m), new ProfitLevel(1m, 25m)] };

    private static readonly ProfitPlan Trailing = new ProfitPlan { TrailingTrigger = 1m, TrailingDistance = 0.5m };

    // ------------------------------------------------------------------ 6.1 the levels and the trailing stop

    // Spec «Два рубежа»; the rows of the orders are written before they are sent: the first send got no answer, and the
    // attempt is counted on its row.
    [Test]
    public async Task Two_levels_are_placed_at_their_prices_after_the_entry_and_written_before_the_send()
    {
        _bench.Main.Answer("order-create", ExchangeAnswer.Accepted, new ExchangeAnswer(ExchangeAnswerKind.Temporary, null, "no answer"));
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters);

        await Poll.Until("both levels are at Bybit", () => Task.FromResult(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Count == 2));

        Assert.That(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Select(order => (order.Side, order.Quantity, order.Price, order.ReduceOnly)), Is.EquivalentTo(new[]
        {
            (TradeSide.Short, 0.1m, (decimal?)100.50m, true),
            (TradeSide.Short, 0.1m, (decimal?)101.00m, true)
        }));
        await Poll.Until("both levels are sent", async () => (await Levels(trade.Id)).All(order => order.Status == TradeOrderStatus.Sent));
        IReadOnlyList<TradeOrder> levels = await Levels(trade.Id);
        Assert.That(levels.Select(order => (order.Level, order.Price, order.Quantity, order.Attempts)), Is.EqualTo(new[] { ((int?)1, (decimal?)100.50m, 0.1m, 2), ((int?)2, (decimal?)101.00m, 0.1m, 1) }));
    }

    // Spec «Рубеж исполнен»; spec trade-risk via 6.4: «Сделка продала половину».
    [Test]
    public async Task A_level_filled_leaves_the_trade_open_and_smaller_with_its_fee_in_the_outcome_and_its_amount_whole()
    {
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters);
        await LevelsSent(trade.Id, 2);

        _bench.Bybit.Price(Pair, 100.50m);

        await Poll.Until("the trade holds 0.3", async () => (await _bench.Read(trade.Id)).Numbers.Held == 0.3m);
        Trade read = await _bench.Read(trade.Id);
        TradeFill sold = (await _bench.Trades.FillsAsync(trade.Id, CancellationToken.None)).Single(fill => fill.Reason == TradeCloseReason.Milestone);
        Assert.Multiple(() =>
        {
            Assert.That(read.State, Is.EqualTo(TradeState.Open));
            Assert.That((sold.Price, sold.Quantity, sold.Fee), Is.EqualTo((100.50m, 0.1m, decimal.Round(0.1m * 100.50m * FakeBybit.MakerFee, 8))));
            Assert.That(read.Numbers.Fees, Is.EqualTo(decimal.Round(0.4m * 100m * FakeBybit.TakerFee, 8) + sold.Fee));
        });
        await Poll.Until("the order of the level is filled", async () => (await Levels(trade.Id))[0].Status == TradeOrderStatus.Filled);

        RiskStateInternal risk = await _bench.Sender.Send(new GetRiskStateQuery());
        Assert.That(risk.OpenAmount, Is.EqualTo(40m), "the amount in the trades counts the amount at the entry");
    }

    // Spec «Рубеж исполнен без стенда».
    [Test]
    public async Task A_level_filled_while_the_bench_did_not_run_is_found_after_the_start()
    {
        WorkerHost first = await _bench.Worker("trader-1");
        Trade trade = await Protected(TwoQuarters);
        await LevelsSent(trade.Id, 2);
        await _bench.Stop(first);

        _bench.Bybit.Price(Pair, 100.60m);
        await _bench.Worker("trader-2");

        await Poll.Until("the trade holds 0.3", async () => (await _bench.Read(trade.Id)).Numbers.Held == 0.3m);
        await Poll.Until("the order of the level is filled", async () => (await Levels(trade.Id))[0].Status == TradeOrderStatus.Filled);
        Assert.That((await _bench.Read(trade.Id)).State, Is.EqualTo(TradeState.Open));
    }

    // Spec «Биржа отказала» (a level).
    [Test]
    public async Task A_level_Bybit_refused_is_marked_and_the_trade_stays_open_with_the_rest_of_the_plan()
    {
        _bench.Main.Answer("order-create", ExchangeAnswer.Accepted, new ExchangeAnswer(ExchangeAnswerKind.Refused, "110007", "ab not enough for new order"));
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters with { TrailingTrigger = 1m, TrailingDistance = 0.5m });

        await Poll.Until("the plan is placed", async () => (await _bench.Read(trade.Id)).Trailing == TrailingState.Placed);

        IReadOnlyList<TradeOrder> levels = await Levels(trade.Id);
        Assert.That(levels.Select(order => (order.Status, order.Refusal)), Is.EqualTo(new[]
        {
            (TradeOrderStatus.Rejected, (string?)"Bybit не принял заявку рубежа: ab not enough for new order"),
            (TradeOrderStatus.Sent, (string?)null)
        }));
        Assert.That((await _bench.Read(trade.Id)).State, Is.EqualTo(TradeState.Open));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(98.00m));
    }

    // Spec «Трейлинг включился» and «Трейлинг закрыл сделку».
    [Test]
    public async Task The_trailing_starts_after_the_trigger_follows_the_best_price_and_closes_the_trade_by_the_trailing()
    {
        await _bench.Worker();
        Trade trade = await Protected(Trailing);
        await Poll.Until("the trailing is placed", async () => (await _bench.Read(trade.Id)).Trailing == TrailingState.Placed);

        _bench.Bybit.Price(Pair, 101.20m);
        _bench.Bybit.Price(Pair, 101.80m);
        FakeBybit.Position position = _bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!;
        Assert.That((position.TrailingStop, position.Stop), Is.EqualTo(((decimal?)101.30m, (decimal?)98.00m)));

        _bench.Bybit.Price(Pair, 101.30m);

        Trade closed = await _bench.Until(trade.Id, TradeState.Closed);
        Assert.That((closed.CloseReason, closed.Numbers.ExitPrice), Is.EqualTo(((TradeCloseReason?)TradeCloseReason.Trailing, (decimal?)101.30m)));
    }

    // Spec «До включения не дошло».
    [Test]
    public async Task A_trailing_that_did_not_start_leaves_the_close_to_the_stop()
    {
        await _bench.Worker();
        Trade trade = await Protected(Trailing);
        await Poll.Until("the trailing is placed", async () => (await _bench.Read(trade.Id)).Trailing == TrailingState.Placed);

        _bench.Bybit.Price(Pair, 100.90m);
        _bench.Bybit.Price(Pair, 97.90m);

        Assert.That((await _bench.Until(trade.Id, TradeState.Closed)).CloseReason, Is.EqualTo(TradeCloseReason.Stop));
    }

    // Spec «Биржа отказала поставить трейлинг».
    [Test]
    public async Task A_trailing_Bybit_refused_is_marked_and_the_trade_stays_open_with_its_stop()
    {
        _bench.Main.Answer("trailing-stop", new ExchangeAnswer(ExchangeAnswerKind.Refused, "10001", "TrailingStop:50 set for Buy position should be lower than base_price"));
        await _bench.Worker();
        Trade trade = await Protected(Trailing);

        await Poll.Until("the trailing is refused", async () => (await _bench.Read(trade.Id)).Trailing == TrailingState.Refused);

        Trade read = await _bench.Read(trade.Id);
        Assert.That((read.State, read.TrailingRefusal), Is.EqualTo((TradeState.Open, (string?)"Bybit: TrailingStop:50 set for Buy position should be lower than base_price")));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(98.00m));
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        Assert.That(_bench.CallsOf("trailing-stop"), Is.EqualTo(1), "a refusal is not tried again");
    }

    // Spec «Трейлинг сняли руками».
    [Test]
    public async Task A_trailing_removed_by_hand_is_not_put_back_and_the_stop_stays()
    {
        await _bench.Worker();
        Trade trade = await Protected(Trailing);
        await Poll.Until("the trailing is placed", async () => (await _bench.Read(trade.Id)).Trailing == TrailingState.Placed);

        _bench.Bybit.TrailingByHand(TradeBench.MainKey, Pair, null);
        _bench.Bybit.StopByHand(TradeBench.MainKey, Pair, 98.00m);
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        Assert.That(_bench.CallsOf("trailing-stop"), Is.EqualTo(1));
        FakeBybit.Position position = _bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!;
        Assert.That((position.Trailing, position.Stop), Is.EqualTo(((decimal?)null, (decimal?)98.00m)));
    }

    // Spec «Стоп после рубежа».
    [Test]
    public async Task After_a_level_the_stop_at_the_breakeven_closes_the_rest_in_the_breakeven()
    {
        await _bench.Worker();
        Trade trade = await Protected(new ProfitPlan { BreakevenTrigger = 0.3m, Levels = [new ProfitLevel(0.5m, 50m)] });
        await LevelsSent(trade.Id, 1);
        await Watching();

        _bench.Bybit.Price(Pair, 100.50m);
        await Poll.Until("the stop is at the breakeven and half is sold", async () => await _bench.Read(trade.Id) is { BreakevenAt: not null, Numbers.Held: 0.2m });
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(100.11m));

        _bench.Bybit.Price(Pair, 100.11m);

        Trade closed = await _bench.Until(trade.Id, TradeState.Closed);
        Assert.That((closed.CloseReason, closed.Numbers.Entered), Is.EqualTo(((TradeCloseReason?)TradeCloseReason.Breakeven, 0.4m)));
        Assert.That((await _bench.Trades.FillsAsync(trade.Id, CancellationToken.None)).Single(fill => fill.Reason == TradeCloseReason.Breakeven).Quantity, Is.EqualTo(0.2m));
    }

    // Spec «Два рубежа по половине».
    [Test]
    public async Task Two_halves_sold_on_two_levels_close_the_trade_by_the_level_with_both_in_the_outcome()
    {
        await _bench.Worker();
        Trade trade = await Protected(new ProfitPlan { Levels = [new ProfitLevel(0.5m, 50m), new ProfitLevel(1m, 50m)] });
        await LevelsSent(trade.Id, 2);

        _bench.Bybit.Price(Pair, 100.50m);
        _bench.Bybit.Price(Pair, 101.00m);

        Trade closed = await _bench.Until(trade.Id, TradeState.Closed);
        decimal fees = decimal.Round(0.4m * 100m * FakeBybit.TakerFee, 8) + decimal.Round(0.2m * 100.50m * FakeBybit.MakerFee, 8) + decimal.Round(0.2m * 101m * FakeBybit.MakerFee, 8);
        Assert.That((closed.CloseReason, closed.Result), Is.EqualTo(((TradeCloseReason?)TradeCloseReason.Milestone, (decimal?)(0.2m * 0.50m + 0.2m * 1m - fees))));
    }

    // Spec «Выключили при открытой сделке».
    [Test]
    public async Task A_trade_opened_with_a_plan_keeps_it_when_the_protection_is_switched_off()
    {
        await _bench.Worker();
        Trade trade = await Protected(new ProfitPlan { BreakevenTrigger = 0.3m, Levels = [new ProfitLevel(1m, 50m)], TrailingTrigger = 1.5m, TrailingDistance = 0.5m });
        await LevelsSent(trade.Id, 1);
        await Poll.Until("the trailing is placed", async () => (await _bench.Read(trade.Id)).Trailing == TrailingState.Placed);
        await Watching();

        await Protect(ProfitPlan.None, on: false);
        _bench.Bybit.Price(Pair, 100.30m);

        await Poll.Until("the stop is at the breakeven", async () => (await _bench.Read(trade.Id)).BreakevenAt is not null);
        FakeBybit.Position position = _bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!;
        Assert.That((position.Stop, position.Trailing, _bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Count), Is.EqualTo(((decimal?)100.11m, (decimal?)0.50m, 1)));
    }

    // A trade without a plan sends no new request: no limit order, no cancel, no trailing, no move of its stop, no read of the
    // rules of the pair by the Worker.
    [Test]
    public async Task A_trade_without_a_plan_is_led_by_the_same_requests_as_before()
    {
        await _bench.Worker();
        Trade trade = await _bench.Opened();
        int rules = _bench.CallsOf("instruments-info");

        _bench.Bybit.Price("SOLUSDT", 238.50m);
        _bench.Bybit.Price("SOLUSDT", 245.60m);
        await _bench.Until(trade.Id, TradeState.Closed);
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        Assert.That(trade.Plan, Is.EqualTo(ProfitPlan.None));
        Assert.That(_bench.Bybit.CallsNow().Select(call => call.Call), Does.Not.Contain("order-cancel").And.Not.Contain("trailing-stop").And.Not.Contain("trading-stop"));
        Assert.That((_bench.CallsOf("order-create"), _bench.CallsOf("instruments-info")), Is.EqualTo((1, rules)));
        Assert.That(_bench.Bybit.OrdersOf(TradeBench.MainKey).All(order => order.Request.Price is null), Is.True);
    }

    // ------------------------------------------------------------------ 6.2 the breakeven

    // Spec «Порог пройден».
    [Test]
    public async Task The_price_past_the_trigger_moves_the_stop_of_the_trade_and_of_the_position_to_the_breakeven()
    {
        await _bench.Worker();
        Trade trade = await Protected(Breakeven);
        await Watching();

        _bench.Bybit.Price(Pair, 100.30m);

        await Poll.Until("the stop is at the breakeven", async () => (await _bench.Read(trade.Id)).BreakevenAt is not null);
        Trade read = await _bench.Read(trade.Id);
        Assert.That((read.BreakevenStop, read.ActiveStop, read.Stop, read.StopFailures), Is.EqualTo(((decimal?)100.11m, 100.11m, 98.00m, 0)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(100.11m));
    }

    // Spec «Цена не дошла до порога».
    [Test]
    public async Task A_price_short_of_the_trigger_leaves_the_stop()
    {
        await _bench.Worker();
        Trade trade = await Protected(Breakeven);
        await Watching();

        _bench.Bybit.Price(Pair, 100.25m);
        _bench.Bybit.Price(Pair, 100.05m);
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        Assert.That((await _bench.Read(trade.Id)).BreakevenStop, Is.Null);
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(98.00m));
    }

    // Spec «Разворот после переноса».
    [Test]
    public async Task A_reversal_to_the_breakeven_closes_the_trade_in_the_breakeven()
    {
        await _bench.Worker();
        Trade trade = await Protected(Breakeven);
        await Watching();
        _bench.Bybit.Price(Pair, 100.30m);
        await Poll.Until("the stop is at the breakeven", async () => (await _bench.Read(trade.Id)).BreakevenAt is not null);

        _bench.Bybit.Price(Pair, 100.11m);

        Trade closed = await _bench.Until(trade.Id, TradeState.Closed);
        Assert.That((closed.CloseReason, closed.Numbers.ExitPrice), Is.EqualTo(((TradeCloseReason?)TradeCloseReason.Breakeven, (decimal?)100.11m)));
    }

    // Spec «Цена успела вернуться»: the refusal is not a failure of the stop, and the move goes again.
    [Test]
    public async Task A_move_Bybit_refused_leaves_the_first_stop_is_not_counted_and_goes_again_at_the_next_pass()
    {
        await _bench.Worker();
        Trade trade = await Protected(Breakeven);
        await Watching();
        _bench.Main.Answer("trading-stop", new ExchangeAnswer(ExchangeAnswerKind.Refused, "10001", "StopLoss:10011000 set for Buy position should lower than base_price:10005000"));

        _bench.Bybit.Price(Pair, 100.30m);
        await Poll.Until("the move was refused", () => Task.FromResult(_bench.CallsOf("trading-stop") == 1));
        await Poll.Until("the stop of the trade is back", async () => (await _bench.Read(trade.Id)).BreakevenStop is null);
        Trade refused = await _bench.Read(trade.Id);
        Assert.That((refused.ActiveStop, refused.StopFailures, refused.State), Is.EqualTo((98.00m, 0, TradeState.Open)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(98.00m));

        // Back short of the trigger and past it again (review of the main session, finding 2).
        _bench.Bybit.Price(Pair, 100.20m);
        _bench.Bybit.Price(Pair, 100.35m);

        await Poll.Until("the stop is at the breakeven", async () => (await _bench.Read(trade.Id)).BreakevenAt is not null);
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(100.11m));
    }

    // Spec «Стенд не работал»: the trigger is checked with the price now.
    [Test]
    public async Task A_pass_while_the_bench_did_not_run_is_not_brought_back()
    {
        WorkerHost first = await _bench.Worker("trader-1");
        Trade trade = await Protected(Breakeven);
        await _bench.Stop(first);

        _bench.Bybit.Price(Pair, 100.40m);
        _bench.Bybit.Price(Pair, 100.05m);
        await _bench.Worker("trader-2");
        await Watching();
        _bench.Bybit.Price(Pair, 100.05m);
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        Assert.That((await _bench.Read(trade.Id)).BreakevenStop, Is.Null);
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(98.00m));
    }

    // Spec «Стоп уже ближе».
    [Test]
    public async Task A_stop_on_Bybit_already_nearer_than_the_breakeven_stays_there()
    {
        await _bench.Worker();
        Trade trade = await Protected(Breakeven);
        await Watching();
        _bench.Bybit.StopByHand(TradeBench.MainKey, Pair, 100.20m);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        int stops = _bench.CallsOf("trading-stop");

        _bench.Bybit.Price(Pair, 100.30m);

        await Poll.Until("the breakeven is the stop of the trade", async () => (await _bench.Read(trade.Id)).BreakevenAt is not null);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.That((await _bench.Read(trade.Id)).ActiveStop, Is.EqualTo(100.11m));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(100.20m));
        Assert.That(_bench.CallsOf("trading-stop"), Is.EqualTo(stops));
    }

    // Design.md, decision 4: the Worker fell between the write of the breakeven and its send; the guard of the stop sends it.
    [Test]
    public async Task A_breakeven_written_and_not_sent_is_sent_by_the_guard_of_the_stop()
    {
        await _bench.Worker();
        Trade trade = await Protected(Breakeven);
        // Above the breakeven and short of the trigger: Bybit takes the stop, and the Worker itself does not move it.
        _bench.Bybit.Price(Pair, 100.20m);
        await _bench.Trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Trade.BreakevenStop = 100.11m;
            return true;
        }, null, CancellationToken.None);

        _bench.Bybit.StopByHand(TradeBench.MainKey, Pair, 98.00m);

        await Poll.Until("the breakeven is confirmed", async () => (await _bench.Read(trade.Id)).BreakevenAt is not null);
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(100.11m));
        Assert.That((await _bench.Read(trade.Id)).StopFailures, Is.Zero);
    }

    // ------------------------------------------------------------------ 6.3 the orders of the levels cancelled

    // Spec «Сработал стоп».
    [Test]
    public async Task The_stop_filled_on_Bybit_cancels_the_orders_of_the_levels_within_five_seconds()
    {
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters);
        await LevelsSent(trade.Id, 2);

        _bench.Bybit.Price(Pair, 97.90m);
        Assert.That((await _bench.Until(trade.Id, TradeState.Closed)).CloseReason, Is.EqualTo(TradeCloseReason.Stop));

        await Poll.Until("no order of a level is at Bybit", () => Task.FromResult(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Count == 0), TimeSpan.FromSeconds(5));
        await Poll.Until("the orders are cancelled", async () => (await AllLevels(trade.Id)).All(order => order.Status == TradeOrderStatus.Cancelled));
    }

    // Spec «Закрыть по рынку»: the cancel goes before the close.
    [Test]
    public async Task A_close_by_the_button_cancels_the_levels_before_the_close_order()
    {
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters);
        await LevelsSent(trade.Id, 2);

        await _bench.Sender.Send(new CloseTradeCommand(trade.Id));

        Assert.That((await _bench.Until(trade.Id, TradeState.Closed)).CloseReason, Is.EqualTo(TradeCloseReason.Manual));
        AssertCancelledBeforeTheClose();
    }

    // Spec «Срок вышел».
    [Test]
    public async Task At_the_end_of_the_idea_the_levels_are_cancelled_and_the_trade_closes_by_the_time()
    {
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters, TimeSpan.FromSeconds(6));
        await LevelsSent(trade.Id, 2);

        Assert.That((await _bench.Until(trade.Id, TradeState.Closed, TimeSpan.FromSeconds(30))).CloseReason, Is.EqualTo(TradeCloseReason.Time));
        AssertCancelledBeforeTheClose();
    }

    // Spec «Стоп-кран».
    [Test]
    public async Task The_emergency_stop_cancels_the_levels_and_closes_the_trade()
    {
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters);
        await LevelsSent(trade.Id, 2);

        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync("INSERT INTO trade_halt (id, halted_at, loss, limit_value) VALUES (1, now(), 52.10, 50) ON CONFLICT (id) DO UPDATE SET halted_at = now(), loss = 52.10, limit_value = 50");
        }

        Assert.That((await _bench.Until(trade.Id, TradeState.Closed)).CloseReason, Is.EqualTo(TradeCloseReason.Halt));
        AssertCancelledBeforeTheClose();
    }

    // Spec «Стоп сработал без стенда».
    [Test]
    public async Task A_stop_filled_while_the_bench_did_not_run_has_its_levels_cancelled_after_the_start()
    {
        WorkerHost first = await _bench.Worker("trader-1");
        Trade trade = await Protected(TwoQuarters);
        await LevelsSent(trade.Id, 2);
        await _bench.Stop(first);

        _bench.Bybit.Price(Pair, 97.90m);
        Assert.That(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey), Has.Count.EqualTo(2), "the exchange leaves them");
        await _bench.Worker("trader-2");

        Assert.That((await _bench.Until(trade.Id, TradeState.Closed)).CloseReason, Is.EqualTo(TradeCloseReason.Stop));
        await Poll.Until("no order of a level is at Bybit", () => Task.FromResult(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Count == 0), TimeSpan.FromSeconds(5));
    }

    // ------------------------------------------------------------------ the bench of these tests

    // A long of 0.4 TSTUSDT at 100.00, stop 98.00, target 103.00, with the plan switched on; open.
    // ------------------------------------------------------------------ change add-to-trade, 4.4: the plan after an add

    // Spec «Рубеж от новой средней»: the add of 0.4 at 101.50 gives the mean 100.75; the old order is cancelled before the new
    // one goes, so the orders never sell more than the position.
    [Test]
    public async Task After_an_add_the_level_is_placed_anew_from_the_new_mean_on_all_the_entries()
    {
        await _bench.Worker();
        Trade trade = await Protected(new ProfitPlan { Levels = [new ProfitLevel(2m, 50m)] });
        await LevelsSent(trade.Id, 1);
        _bench.Bybit.Price(Pair, 101.50m);

        await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 40.6m));

        await Poll.Until("the new level is sent", async () => (await Levels(trade.Id)).Any(order => order is { Status: TradeOrderStatus.Sent, Price: 102.77m }));
        IReadOnlyList<TradeOrder> levels = await Levels(trade.Id);
        string[] calls = [.. _bench.Bybit.CallsNow().Where(call => call.Symbol == Pair).Select(call => call.Call)];
        Assert.Multiple(() =>
        {
            Assert.That(levels.Select(order => (order.Level, order.Price, order.Quantity, order.Status)), Is.EqualTo(new[]
            {
                ((int?)1, (decimal?)102.00m, 0.2m, TradeOrderStatus.Cancelled),
                ((int?)1, (decimal?)102.77m, 0.4m, TradeOrderStatus.Sent)
            }));
            Assert.That(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Select(order => (order.Side, order.Quantity, order.Price)), Is.EqualTo(new[] { (TradeSide.Short, 0.4m, (decimal?)102.77m) }));
            Assert.That(Array.LastIndexOf(calls, "order-cancel"), Is.LessThan(Array.LastIndexOf(calls, "order-create")), "the old level is cancelled before the new one goes");
        });
    }

    // Spec «Исполненный рубеж»: the first level sold 0.2 at 101.00; the add of 0.2 at 101.00 gives the mean 100.50 of the
    // position and 0.6 entered; only the second level goes again, at 102.51 for half of all the entries.
    [Test]
    public async Task After_an_add_a_filled_level_is_not_placed_again()
    {
        await _bench.Worker();
        Trade trade = await Protected(new ProfitPlan { Levels = [new ProfitLevel(1m, 50m), new ProfitLevel(2m, 50m)] });
        await LevelsSent(trade.Id, 2);
        _bench.Bybit.Price(Pair, 101.00m);
        await Poll.Until("the first level filled", async () => (await Levels(trade.Id))[0].Status == TradeOrderStatus.Filled && (await _bench.Read(trade.Id)).Numbers.Held == 0.2m);

        await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 20.2m));

        await Poll.Until("the second level is sent anew", async () => (await Levels(trade.Id)).Any(order => order is { Status: TradeOrderStatus.Sent, Price: 102.51m }));
        IReadOnlyList<TradeOrder> levels = await Levels(trade.Id);
        Assert.Multiple(() =>
        {
            Assert.That(levels.Count(order => order.Level == 1), Is.EqualTo(1), "the filled level stays alone");
            Assert.That(levels.Single(order => order is { Level: 2, Status: TradeOrderStatus.Sent }).Quantity, Is.EqualTo(0.3m));
            Assert.That(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Select(order => (order.Quantity, order.Price)), Is.EqualTo(new[] { (0.3m, (decimal?)102.51m) }));
            Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Size, Is.EqualTo(0.4m));
        });
    }

    // Spec «Трейлинг от новой средней».
    [Test]
    public async Task After_an_add_the_trailing_goes_to_Bybit_anew_from_the_new_mean()
    {
        await _bench.Worker();
        Trade trade = await Protected(Trailing);
        await Poll.Until("the trailing is placed", async () => (await _bench.Read(trade.Id)).Trailing == TrailingState.Placed);
        _bench.Bybit.Price(Pair, 101.50m);

        await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 40.6m));

        await Poll.Until("the trailing starts from the new mean", () => Task.FromResult(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.TrailingActive == 101.76m));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Trailing, Is.EqualTo(0.50m), "0.5 % of 100.75 on the step of the price");
        await Poll.Until("the trailing is placed again", async () => (await _bench.Read(trade.Id)).Trailing == TrailingState.Placed);
    }

    // Spec «Безубыток уже перенесён, цена прошла новую цену»: the stop at 100.11; the add of 0.4 at 102.00 gives the mean
    // 101.00 and the breakeven 101.12.
    [Test]
    public async Task After_an_add_a_breakeven_the_price_passed_moves_to_the_new_breakeven_on_Bybit()
    {
        await _bench.Worker();
        Trade trade = await Protected(Breakeven);
        await Watching();
        _bench.Bybit.Price(Pair, 100.30m);
        await Poll.Until("the stop is at the breakeven", async () => (await _bench.Read(trade.Id)).BreakevenAt is not null);
        _bench.Bybit.Price(Pair, 102.00m);

        await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 40.8m));

        await Poll.Until("the new breakeven is at Bybit", () => Task.FromResult(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop == 101.12m));
        await Poll.Until("the new breakeven is confirmed", async () => (await _bench.Read(trade.Id)).BreakevenAt is not null);
        Trade read = await _bench.Read(trade.Id);
        Assert.That((read.Numbers.EntryPrice, read.BreakevenStop, read.ActiveStop), Is.EqualTo(((decimal?)101.00m, (decimal?)101.12m, 101.12m)));
    }

    // Spec «Безубыток уже перенесён, цена не прошла новую цену»: the add of 0.4 at 100.20 gives the mean 100.10 and the
    // breakeven 100.22, beyond the price.
    [Test]
    public async Task After_an_add_a_breakeven_the_price_did_not_pass_is_taken_back_and_the_stop_of_the_trade_goes()
    {
        await _bench.Worker();
        Trade trade = await Protected(Breakeven);
        await Watching();
        _bench.Bybit.Price(Pair, 100.30m);
        await Poll.Until("the stop is at the breakeven", async () => (await _bench.Read(trade.Id)).BreakevenAt is not null);
        _bench.Bybit.Price(Pair, 100.20m);

        await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 40.08m));

        await Poll.Until("the stop of the trade is at Bybit", () => Task.FromResult(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop == 98.00m));
        Trade read = await _bench.Read(trade.Id);
        Assert.That((read.Numbers.EntryPrice, read.BreakevenStop, read.BreakevenAt, read.ActiveStop), Is.EqualTo(((decimal?)100.10m, (decimal?)null, (DateTimeOffset?)null, 98.00m)));
    }

    private async Task<Trade> Protected(ProfitPlan plan, TimeSpan? left = null)
    {
        _bench.Bybit.Pair(Pair, 100m);
        await Protect(plan);
        Trade trade = await _bench.Enter(await _bench.Idea(Pair, EntrySide.Long, 100, 98, 103, left), amount: 40m);
        return await _bench.Until(trade.Id, TradeState.Open);
    }

    private async Task Protect(ProfitPlan plan, bool on = true)
    {
        ITradeSettingsRepository settings = _bench.Api.Services.GetRequiredService<ITradeSettingsRepository>();
        await settings.SaveAsync((await settings.GetAsync(CancellationToken.None)) with { ProfitProtection = on, Profit = plan }, CancellationToken.None);
    }

    // The trading Worker follows the prices of the pair: its stream is open and the trade is watched.
    private async Task Watching()
    {
        await Poll.Until("the prices of the pair are followed", () => Task.FromResult(_bench.Bybit.PriceSymbols().Contains(Pair)));
        await Task.Delay(TimeSpan.FromMilliseconds(200));
    }

    private async Task LevelsSent(Guid trade, int count)
    {
        await Poll.Until($"{count} levels are sent", async () => (await Levels(trade)).Count(order => order.Status == TradeOrderStatus.Sent) == count);
    }

    private async Task<IReadOnlyList<TradeOrder>> Levels(Guid trade)
    {
        return [.. (await _bench.Orders(trade)).Where(order => order.Purpose == TradeOrderPurpose.Milestone)];
    }

    // The orders of the levels of a trade that may no longer hold its pair.
    private static async Task<IReadOnlyList<TradeOrder>> AllLevels(Guid trade)
    {
        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        IEnumerable<(int Number, string Status)> rows = await connection.QueryAsync<(int, string)>("SELECT number, status FROM trade_orders WHERE trade_id = @Id AND purpose = 'milestone' ORDER BY number", new { Id = trade });
        return [.. rows.Select(row => new TradeOrder(trade, row.Number, TradeOrderPurpose.Milestone, null, 0m, Enum.Parse<TradeOrderStatus>(row.Status, true), 0, DateTimeOffset.MinValue, null, null, DateTimeOffset.MinValue))];
    }

    private void AssertCancelledBeforeTheClose()
    {
        string[] calls = [.. _bench.Bybit.CallsNow().Where(call => call.Symbol == Pair).Select(call => call.Call)];
        int lastCancel = Array.LastIndexOf(calls, "order-cancel");
        int close = Array.LastIndexOf(calls, "order-create");
        Assert.That(calls.Count(call => call == "order-cancel"), Is.EqualTo(2));
        Assert.That(lastCancel, Is.LessThan(close), "the levels are cancelled before the close goes");
        Assert.That(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey), Is.Empty);
    }
}
