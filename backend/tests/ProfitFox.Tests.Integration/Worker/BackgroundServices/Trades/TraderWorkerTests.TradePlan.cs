using ProfitFox.Application.Commands.Trades.ChangeTradePlan;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Tests.Integration.Application.Commands.Trades;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Trades;

/// <summary>
///     Change edit-trade-stop-and-plan, tasks 5.1 and 5.2 (design.md, decisions 7 and 8; spec trade-profit-protection «Смена
///     рубежей сделки», «Смена трейлинга сделки»): the trading Worker cancels on <see cref="Exchange.FakeBybit" /> the orders of
///     the levels the owner took away before it places the new ones, keeps a level filled before its cancel, does not place a
///     level that would sell more than is left, and sends a changed trailing stop or takes away one removed.
/// </summary>
public sealed partial class TraderWorkerTests
{
    // Spec «Рубеж сдвинут»: the order of 101.00 is cancelled, the one of 101.50 placed; the level of the same numbers stays.
    [Test]
    public async Task A_moved_level_is_cancelled_on_Bybit_and_the_new_one_is_placed()
    {
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters);
        await LevelsSent(trade.Id, 2);

        await _bench.Sender.Send(new ChangeTradePlanCommand(trade.Id, [new ProfitLevel(0.5m, 25m), new ProfitLevel(1.5m, 50m)], null, null));

        await Poll.Until("the new level is at Bybit", () => Task.FromResult(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Any(order => order.Price == 101.50m)));
        Assert.That(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Select(order => (order.Quantity, order.Price, order.ReduceOnly)), Is.EquivalentTo(new[]
        {
            (0.1m, (decimal?)100.50m, true), (0.2m, (decimal?)101.50m, true)
        }));
        Assert.That((await _bench.Read(trade.Id)).Plan.Levels, Is.EqualTo(new[] { new ProfitLevel(0.5m, 25m), new ProfitLevel(1.5m, 50m) }));
    }

    // Design.md, decision 7: no new order goes while an old one is not cancelled.
    [Test]
    public async Task A_new_level_waits_until_the_old_one_is_cancelled()
    {
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters);
        await LevelsSent(trade.Id, 2);
        var lost = new ExchangeAnswer(ExchangeAnswerKind.Temporary, null, "no answer");
        _bench.Main.Answer("order-cancel", lost);

        await _bench.Sender.Send(new ChangeTradePlanCommand(trade.Id, [new ProfitLevel(1.5m, 50m)], null, null));

        await Poll.Until("a cancel was tried", () => Task.FromResult(_bench.CallsOf("order-cancel") >= 1));
        Assert.That(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Any(order => order.Price == 101.50m), Is.False, "the new level waits");

        await Poll.Until("the new level is at Bybit", () => Task.FromResult(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Select(order => order.Price).SequenceEqual([101.50m])), TimeSpan.FromSeconds(20));
    }

    // Spec «Исполненный рубеж остаётся».
    [Test]
    public async Task A_filled_level_stays_and_the_other_is_replaced()
    {
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters);
        await LevelsSent(trade.Id, 2);
        _bench.Bybit.Price(Pair, 100.50m);
        await Poll.Until("the first level is filled", async () => (await Levels(trade.Id)).Any(order => order.Status == TradeOrderStatus.Filled));

        await _bench.Sender.Send(new ChangeTradePlanCommand(trade.Id, [new ProfitLevel(1.5m, 30m)], null, null));

        await Poll.Until("the new level is at Bybit", () => Task.FromResult(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Select(order => order.Price).SequenceEqual([101.50m])));
        Trade read = await _bench.Read(trade.Id);
        Assert.That(read.Plan.Levels, Is.EqualTo(new[] { new ProfitLevel(0.5m, 25m), new ProfitLevel(1.5m, 30m) }));
        Assert.That((read.State, read.Numbers.Held), Is.EqualTo((TradeState.Open, 0.3m)));
    }

    // Spec «Все рубежи убраны».
    [Test]
    public async Task Every_level_taken_away_is_cancelled_and_the_trade_goes_on_with_its_stop()
    {
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters);
        await LevelsSent(trade.Id, 2);

        await _bench.Sender.Send(new ChangeTradePlanCommand(trade.Id, [], null, null));

        await Poll.Until("no level is at Bybit", () => Task.FromResult(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Count == 0));
        Assert.That((await _bench.Read(trade.Id)).State, Is.EqualTo(TradeState.Open));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(98.00m));
    }

    // Spec «Биржа отказала» (a new level).
    [Test]
    public async Task A_new_level_Bybit_refused_is_marked_and_the_trade_stays_open()
    {
        await _bench.Worker();
        Trade trade = await Protected(TwoQuarters);
        await LevelsSent(trade.Id, 2);
        _bench.Main.Answer("order-create", new ExchangeAnswer(ExchangeAnswerKind.Refused, "110007", "ab not enough for new order"));

        await _bench.Sender.Send(new ChangeTradePlanCommand(trade.Id, [new ProfitLevel(0.5m, 25m), new ProfitLevel(1.5m, 50m)], null, null));

        await Poll.Until("the new level is refused", async () => (await Levels(trade.Id)).Any(order => order.Status == TradeOrderStatus.Rejected));
        TradeOrder refused = (await Levels(trade.Id)).Single(order => order.Status == TradeOrderStatus.Rejected);
        Assert.That((refused.Price, refused.Refusal), Is.EqualTo(((decimal?)101.50m, (string?)"Bybit не принял заявку рубежа: ab not enough for new order")));
        Assert.That((await _bench.Read(trade.Id)).State, Is.EqualTo(TradeState.Open));
        Assert.That(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey).Select(order => order.Price), Is.EqualTo(new decimal?[] { 100.50m }));
    }

    // Spec «Рубеж исполнился при смене»: the old half fills while its cancel had no answer, the new 80 % is not placed.
    [Test]
    public async Task A_level_filled_before_its_cancel_stays_filled_and_a_new_one_beyond_what_is_left_is_not_placed()
    {
        await _bench.Worker();
        Trade trade = await Protected(new ProfitPlan { Levels = [new ProfitLevel(1m, 50m)] });
        await LevelsSent(trade.Id, 1);
        _bench.Main.Answer("order-cancel", new ExchangeAnswer(ExchangeAnswerKind.Temporary, null, "no answer"));

        await _bench.Sender.Send(new ChangeTradePlanCommand(trade.Id, [new ProfitLevel(1.5m, 80m)], null, null));
        await Poll.Until("a cancel was tried", () => Task.FromResult(_bench.CallsOf("order-cancel") >= 1));
        _bench.Bybit.Price(Pair, 101.00m);

        await Poll.Until("the new level is refused", async () => (await Levels(trade.Id)).Any(order => order.Refusal == "доля больше остатка"), TimeSpan.FromSeconds(20));
        Trade read = await _bench.Read(trade.Id);
        Assert.That((read.State, read.Numbers.Held), Is.EqualTo((TradeState.Open, 0.2m)));
        Assert.That((await Levels(trade.Id)).Count(order => order.Status == TradeOrderStatus.Filled), Is.EqualTo(1));
        Assert.That(_bench.Bybit.OpenOrdersOf(TradeBench.MainKey), Is.Empty);
    }

    // Spec «Расстояние сменили».
    [Test]
    public async Task A_changed_trailing_goes_to_Bybit_with_its_new_numbers()
    {
        await _bench.Worker();
        Trade trade = await Protected(Trailing);
        await Poll.Until("the trailing is placed", async () => (await _bench.Read(trade.Id)).Trailing == TrailingState.Placed);

        await _bench.Sender.Send(new ChangeTradePlanCommand(trade.Id, [], 1.5m, 0.7m));

        await Poll.Until("the new trailing is at Bybit", () => Task.FromResult(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair) is { Trailing: 0.70m, TrailingActive: 101.50m }));
        Assert.That((await _bench.Read(trade.Id)).Trailing, Is.EqualTo(TrailingState.Placed));
    }

    // Spec «Трейлинг сделке без плана».
    [Test]
    public async Task A_trade_without_a_plan_gets_its_trailing_on_Bybit()
    {
        await _bench.Worker();
        Trade trade = await Protected(ProfitPlan.None);

        await _bench.Sender.Send(new ChangeTradePlanCommand(trade.Id, [], 2m, 1m));

        await Poll.Until("the trailing is at Bybit", () => Task.FromResult(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair) is { Trailing: 1.00m, TrailingActive: 102.00m }));
    }

    // Spec «Трейлинг убран».
    [Test]
    public async Task A_removed_trailing_is_taken_away_on_Bybit_and_the_stop_stays()
    {
        await _bench.Worker();
        Trade trade = await Protected(Trailing);
        await Poll.Until("the trailing is placed", async () => (await _bench.Read(trade.Id)).Trailing == TrailingState.Placed);

        await _bench.Sender.Send(new ChangeTradePlanCommand(trade.Id, [], null, null));

        await Poll.Until("the trailing is taken away", async () => (await _bench.Read(trade.Id)).Trailing == TrailingState.None);
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair) is { Trailing: null, Stop: 98.00m }, Is.True);
    }

    // Spec «Биржа отказала» (the trailing).
    [Test]
    public async Task A_new_trailing_Bybit_refused_is_marked_and_the_trade_stays_open_with_its_stop()
    {
        await _bench.Worker();
        Trade trade = await Protected(ProfitPlan.None);
        _bench.Main.Answer("trailing-stop", new ExchangeAnswer(ExchangeAnswerKind.Refused, "10001", "params error"));

        await _bench.Sender.Send(new ChangeTradePlanCommand(trade.Id, [], 2m, 1m));

        await Poll.Until("the trailing is refused", async () => (await _bench.Read(trade.Id)).Trailing == TrailingState.Refused);
        Trade read = await _bench.Read(trade.Id);
        Assert.That((read.State, read.TrailingRefusal), Is.EqualTo((TradeState.Open, (string?)"Bybit: params error")));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(98.00m));
    }
}
