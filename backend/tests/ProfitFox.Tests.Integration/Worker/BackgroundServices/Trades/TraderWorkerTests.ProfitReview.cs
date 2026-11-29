using ProfitFox.Application.Commands.Trades.CloseTrade;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Integration.Application.Commands.Trades;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Trades;

/// <summary>
///     Change add-profit-protection, the review of the main session: the findings 1 to 8 and the two paths it did not check,
///     each on the trade of <see cref="TraderWorkerTests" /> — a long of 0.4 <c>TSTUSDT</c> at 100.00, stop 98.00, target 103.00.
/// </summary>
public sealed partial class TraderWorkerTests
{
    // A Worker whose pause between two sends is long: what is not answered is not sent again within a test.
    private static readonly IReadOnlyDictionary<string, string?> SlowRetries = WorkerHost.Trading(backoff: "00:01:00");

    // Finding 1: a level whose send got no answer may be at Bybit; the close cancels it there too.
    [Test]
    public async Task A_level_not_answered_is_cancelled_at_Bybit_before_the_close()
    {
        _bench.Main.Answer("order-create", ExchangeAnswer.Accepted, new ExchangeAnswer(ExchangeAnswerKind.Temporary, "lost", "no answer"));
        _bench.Main.LimitsUntold = true;
        await _bench.Worker(trading: SlowRetries);
        Trade trade = await Protected(new ProfitPlan { Levels = [new ProfitLevel(1m, 50m)] });
        await Poll.Until("the level is at Bybit and not answered", async () =>
            _bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Count == 1 && (await Levels(trade.Id)).Single() is { Status: TradeOrderStatus.Pending, Attempts: 1 });

        await _bench.Sender.Send(new CloseTradeCommand(trade.Id));

        await _bench.Until(trade.Id, TradeState.Closed);
        await Poll.Until("no order of a level is at Bybit", () => Task.FromResult(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Count == 0), TimeSpan.FromSeconds(5));
        Assert.That((await AllLevels(trade.Id)).Single().Status, Is.EqualTo(TradeOrderStatus.Cancelled));
    }

    // Finding 1: a cancel Bybit refused is tried again, and the order is cancelled only once Bybit took the cancel.
    [Test]
    public async Task A_cancel_Bybit_refused_is_tried_again()
    {
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters);
        await LevelsSent(trade.Id, 2);
        _bench.Main.Answer("order-cancel", new ExchangeAnswer(ExchangeAnswerKind.Refused, "10001", "params error"));

        _bench.Bybit.Price(Pair, 97.90m);

        await _bench.Until(trade.Id, TradeState.Closed);
        await Poll.Until("no order of a level is at Bybit", () => Task.FromResult(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Count == 0), TimeSpan.FromSeconds(5));
        await Poll.Until("the orders are cancelled", async () => (await AllLevels(trade.Id)).All(order => order.Status == TradeOrderStatus.Cancelled));
        Assert.That(_bench.CallsOf("order-cancel"), Is.EqualTo(3));
    }

    // Finding 2: after a refused move the stop is not sent on every price past the trigger; it goes again once the price came
    // back and passed the trigger anew.
    [Test]
    public async Task A_refused_move_goes_again_only_after_the_price_passed_the_trigger_anew()
    {
        await _bench.Worker(trading: SlowRetries);
        Trade trade = await Protected(Breakeven);
        await Watching();
        var refused = new ExchangeAnswer(ExchangeAnswerKind.Refused, "10001", "StopLoss set for Buy position should lower than base_price");
        _bench.Main.Answer("trading-stop", refused, refused, refused);

        _bench.Bybit.Price(Pair, 100.30m);
        await Poll.Until("the move was refused", async () => _bench.CallsOf("trading-stop") == 1 && (await _bench.Read(trade.Id)).BreakevenStop is null);
        _bench.Bybit.Price(Pair, 100.40m);
        _bench.Bybit.Price(Pair, 100.50m);
        await Task.Delay(TimeSpan.FromMilliseconds(400));
        Assert.That(_bench.CallsOf("trading-stop"), Is.EqualTo(1), "no new move while the price stays past the trigger");

        _bench.Bybit.Price(Pair, 100.20m);
        _bench.Bybit.Price(Pair, 100.35m);

        await Poll.Until("the move goes again", () => Task.FromResult(_bench.CallsOf("trading-stop") == 2));
    }

    // Finding 3: the plan waits for the whole entry: the order is told filled before the fill of its second part.
    [Test]
    public async Task The_plan_is_counted_from_the_whole_entry_when_its_fills_come_late()
    {
        _bench.Main.SplitEntry = 0.5m;
        await _bench.Worker();
        Trade trade = await Protected(new ProfitPlan { Levels = [new ProfitLevel(1m, 50m)] });
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.That(await Levels(trade.Id), Is.Empty, "half the entry is in");

        _bench.Bybit.Release(TradeBench.MainKey);

        await LevelsSent(trade.Id, 1);
        Assert.That((await Levels(trade.Id)).Single().Quantity, Is.EqualTo(0.2m));
    }

    // Finding 3: an entry the exchange ended with a part filled gets its plan from that part once its fills stop coming.
    [Test]
    public async Task The_plan_of_an_entry_filled_in_part_is_counted_from_the_part_once_its_fills_stop()
    {
        _bench.Main.SplitEntry = 0.5m;
        await _bench.Worker();
        Trade trade = await Protected(new ProfitPlan { Levels = [new ProfitLevel(1m, 50m)] });

        await LevelsSent(trade.Id, 1);
        Assert.That((await Levels(trade.Id)).Single().Quantity, Is.EqualTo(0.1m));
    }

    // Finding 4: the Worker fell after Bybit took the breakeven and before it wrote so; the position confirms it.
    [Test]
    public async Task A_breakeven_taken_by_Bybit_and_not_written_is_confirmed_by_the_position()
    {
        await _bench.Worker();
        Trade trade = await Protected(Breakeven);
        _bench.Bybit.Price(Pair, 100.20m);
        await _bench.Trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Trade.BreakevenStop = 100.11m;
            return true;
        }, null, CancellationToken.None);

        _bench.Bybit.StopByHand(TradeBench.MainKey, Pair, 100.11m);

        await Poll.Until("the breakeven is confirmed", async () => (await _bench.Read(trade.Id)).BreakevenAt is not null);
        _bench.Bybit.Price(Pair, 100.11m);
        Assert.That((await _bench.Until(trade.Id, TradeState.Closed)).CloseReason, Is.EqualTo(TradeCloseReason.Breakeven));
    }

    // Finding 5: a trailing stop Bybit already has — «not modified» — is placed.
    [Test]
    public async Task A_trailing_Bybit_already_has_is_placed()
    {
        _bench.Main.Answer("trailing-stop", new ExchangeAnswer(ExchangeAnswerKind.Unchanged, "34040", "not modified"));
        await _bench.Worker();
        Trade trade = await Protected(Trailing);

        await Poll.Until("the trailing is placed", async () => (await _bench.Read(trade.Id)).Trailing == TrailingState.Placed);
    }

    // Finding 6: a trailing stop not answered goes again after a pause that grows, not on every tick.
    [Test]
    public async Task A_trailing_not_answered_goes_again_after_a_pause()
    {
        var none = new ExchangeAnswer(ExchangeAnswerKind.Temporary, null, "no answer");
        _bench.Main.Answer("trailing-stop", none, none, none);
        await _bench.Worker(trading: SlowRetries);
        Trade trade = await Protected(Trailing);
        await Poll.Until("the trailing was tried", () => Task.FromResult(_bench.CallsOf("trailing-stop") == 1));

        await Task.Delay(TimeSpan.FromMilliseconds(500));

        Assert.That(_bench.CallsOf("trailing-stop"), Is.EqualTo(1));
        Assert.That((await _bench.Read(trade.Id)).Trailing, Is.EqualTo(TrailingState.None));
    }

    // Finding 7: a close refused leaves the trade open without its levels; they are told as cancelled before the close.
    [Test]
    public async Task A_refused_close_leaves_the_levels_cancelled_with_their_reason()
    {
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters);
        await LevelsSent(trade.Id, 2);
        _bench.Main.Answer("order-create", new ExchangeAnswer(ExchangeAnswerKind.Refused, "110017", "reduce-only order has same side with current position"));

        await _bench.Sender.Send(new CloseTradeCommand(trade.Id));

        await Poll.Until("the close is refused", async () => await _bench.Read(trade.Id) is { State: TradeState.Open, Reason: not null });
        Assert.That((await Levels(trade.Id)).Select(order => (order.Status, order.Refusal)), Is.EqualTo(new[]
        {
            (TradeOrderStatus.Cancelled, (string?)"снят перед закрытием по рынку"),
            (TradeOrderStatus.Cancelled, (string?)"снят перед закрытием по рынку")
        }));
    }

    // Finding 8: a trade put in «Ошибка» has its levels cancelled at Bybit; its stop stays.
    [Test]
    public async Task A_trade_in_error_has_its_levels_cancelled_and_keeps_its_stop()
    {
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters);
        await LevelsSent(trade.Id, 2);

        _bench.Bybit.ByHand(TradeBench.MainKey, Pair, TradeSide.Long, 0.1m);

        await _bench.Until(trade.Id, TradeState.Error);
        await Poll.Until("no order of a level is at Bybit", () => Task.FromResult(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Count == 0), TimeSpan.FromSeconds(5));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(98.00m));
    }

    // Not checked by the review (a): a snapshot of the position from before the fill of a level, told after it, is not an
    // increase of the position.
    [Test]
    public async Task A_snapshot_of_the_position_older_than_the_fill_of_a_level_does_not_put_the_trade_in_error()
    {
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters);
        await LevelsSent(trade.Id, 2);
        _bench.Bybit.Price(Pair, 100.50m);
        await Poll.Until("the trade holds 0.3", async () => (await _bench.Read(trade.Id)).Numbers.Held == 0.3m);

        _bench.Bybit.Tell(TradeBench.MainKey, new ExchangePosition(Pair, TradeSide.Long, 0.4m, 100m, 98m, 103m, 3m, true, 0.2m, 100.5m));
        await Task.Delay(TimeSpan.FromMilliseconds(400));

        Assert.That((await _bench.Read(trade.Id)).State, Is.EqualTo(TradeState.Open));
    }

    // Spec «Трейлинг-стоп» / «Стенд не работает»: Bybit closes the position by the trailing stop by itself, and the Worker
    // started after it closes the trade «по трейлингу».
    [Test]
    public async Task The_trailing_closes_the_position_while_the_bench_does_not_run()
    {
        WorkerHost first = await _bench.Worker("trader-1");
        Trade trade = await Protected(Trailing);
        await Poll.Until("the trailing is placed", async () => (await _bench.Read(trade.Id)).Trailing == TrailingState.Placed);
        await _bench.Stop(first);

        _bench.Bybit.Price(Pair, 101.20m);
        _bench.Bybit.Price(Pair, 101.80m);
        _bench.Bybit.Price(Pair, 101.30m);
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair), Is.Null);
        await _bench.Worker("trader-2");

        Assert.That((await _bench.Until(trade.Id, TradeState.Closed)).CloseReason, Is.EqualTo(TradeCloseReason.Trailing));
    }
}
