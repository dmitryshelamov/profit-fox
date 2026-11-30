using ProfitFox.Application.Commands.Trades.DropTradeHandStop;
using ProfitFox.Application.Commands.Trades.SetTradeHandStop;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Tests.Integration.Application.Commands.Trades;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Trades;

/// <summary>
///     Change edit-trade-stop-and-plan, task 3.2, as change hand-stop-over-loss-limit, task 3.3, rewrote it (design.md,
///     decisions 3 and 7; spec trade-risk «Стоп идеи сделки на бирже», «Стоп идеи сделки за ценой», «Смена предела потери у
///     открытых сделок», «Вернуть стоп к риску», trade-profit-protection «Стоп идеи сделки и безубыток»): the stop the owner set
///     by hand goes to <see cref="Exchange.FakeBybit" /> by the path of a stop counted anew — nearer or farther, beyond the
///     limit too —, a refusal is kept with its reason and tried again, a stop the price passed closes the trade «по стопу», a
///     new limit leaves it, the stop back at «Риск» goes too, and the nearer of the stop and the breakeven is the one in force.
/// </summary>
public sealed partial class TraderWorkerTests
{
    // Spec «Стоп отодвинут».
    [Test]
    public async Task A_farther_stop_set_by_hand_goes_to_Bybit_though_the_stop_there_is_nearer()
    {
        await _bench.Worker();
        Trade trade = await Entered("XPINUSDT", EntrySide.Long, 100m, ideaStop: 92, limit: 10m);
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "XPINUSDT")!.Stop, Is.EqualTo(92m));

        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 91.50m));

        Trade sent = await Sent(trade.Id);
        Assert.That((sent.Stop, sent.StopSource, sent.StopRefusal), Is.EqualTo((91.50m, StopSource.Hand, (string?)null)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "XPINUSDT")!.Stop, Is.EqualTo(91.50m));
    }

    // Spec «Стоп ставится», «Стенд не работал».
    [Test]
    public async Task A_stop_set_while_the_Worker_does_not_run_waits_marked_and_goes_once_it_runs()
    {
        WorkerHost worker = await _bench.Worker();
        Trade trade = await Entered("XPINUSDT", EntrySide.Long, 100m, ideaStop: 92, limit: 10m);
        await _bench.Stop(worker);

        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 95m));

        Trade waiting = await _bench.Read(trade.Id);
        Assert.That((waiting.Stop, waiting.StopMoved), Is.EqualTo((95m, true)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "XPINUSDT")!.Stop, Is.EqualTo(92m));

        await _bench.Worker("trader-2");

        await Sent(trade.Id);
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "XPINUSDT")!.Stop, Is.EqualTo(95m));
    }

    // Spec «Биржа отказала».
    [Test]
    public async Task A_refusal_of_Bybit_is_kept_with_its_reason_the_stop_there_stays_and_it_is_tried_again()
    {
        await _bench.Worker();
        Trade trade = await Entered("XPINUSDT", EntrySide.Long, 100m, ideaStop: 92, limit: 10m);
        var refused = new ExchangeAnswer(ExchangeAnswerKind.Refused, "10001", "params error");
        _bench.Main.Answer("trading-stop", refused, refused);

        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 95m));

        await Poll.Until("the refusal is kept", async () => (await _bench.Read(trade.Id)).StopRefusal is not null);
        Trade refusedTrade = await _bench.Read(trade.Id);
        Assert.Multiple(() =>
        {
            Assert.That((refusedTrade.State, refusedTrade.StopRefusal), Is.EqualTo((TradeState.Open, (string?)"Bybit: params error")));
            Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "XPINUSDT")!.Stop, Is.EqualTo(92m));
        });

        Trade sent = await Sent(trade.Id);
        Assert.That((sent.StopRefusal, sent.StopFailures), Is.EqualTo(((string?)null, 0)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "XPINUSDT")!.Stop, Is.EqualTo(95m));
    }

    // Spec «Стоп сняли на Bybit».
    [Test]
    public async Task The_stop_of_the_idea_taken_away_on_Bybit_is_put_back()
    {
        await _bench.Worker();
        Trade trade = await Entered("XPINUSDT", EntrySide.Long, 100m, ideaStop: 92, limit: 10m);
        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 95m));
        await Sent(trade.Id);

        _bench.Bybit.StopByHand(TradeBench.MainKey, "XPINUSDT", null);

        await Poll.Until("the stop is back on Bybit", () => Task.FromResult(_bench.Bybit.PositionOf(TradeBench.MainKey, "XPINUSDT")!.Stop == 95m));
    }

    // Spec «Цена прошла стоп до постановки».
    [Test]
    public async Task A_stop_set_by_hand_the_price_passed_before_the_send_closes_the_trade_by_the_stop()
    {
        WorkerHost worker = await _bench.Worker();
        Trade trade = await Entered("XPINUSDT", EntrySide.Long, 100m, ideaStop: 92, limit: 10m);
        await _bench.Stop(worker);
        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 98m));
        _bench.Bybit.Price("XPINUSDT", 97.50m);

        await _bench.Worker("trader-2");

        Trade closed = await _bench.Until(trade.Id, TradeState.Closed);
        Assert.That((closed.CloseReason, closed.Stop, closed.StopSource), Is.EqualTo(((TradeCloseReason?)TradeCloseReason.Stop, 98m, StopSource.Hand)));
    }

    // Spec «Сделка закрылась раньше»: a trade no longer open does not send its new stop.
    [Test]
    public async Task A_trade_that_closes_before_the_send_does_not_send_the_new_stop()
    {
        WorkerHost worker = await _bench.Worker();
        Trade trade = await Entered("XPINUSDT", EntrySide.Long, 100m, ideaStop: 92, limit: 10m);
        await _bench.Stop(worker);
        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 95m));
        // The old stop 92 on Bybit closes the position before the Worker runs again.
        _bench.Bybit.Price("XPINUSDT", 91m);
        int stops = _bench.CallsOf("trading-stop");

        await _bench.Worker("trader-2");

        Trade closed = await _bench.Until(trade.Id, TradeState.Closed);
        Assert.That(closed.CloseReason, Is.EqualTo(TradeCloseReason.Stop));
        Assert.That(_bench.CallsOf("trading-stop"), Is.EqualTo(stops), "the new stop does not go");
    }

    // Spec «Стоп идеи ближе безубытка»: the stop of the idea nearer than the breakeven goes and is in force.
    [Test]
    public async Task A_stop_of_the_idea_nearer_than_the_breakeven_goes_to_Bybit_and_is_in_force()
    {
        await _bench.Worker();
        Trade trade = await Protected(Breakeven);
        await Watching();
        _bench.Bybit.Price(Pair, 100.30m);
        await Poll.Until("the stop is at the breakeven", async () => (await _bench.Read(trade.Id)).BreakevenAt is not null);

        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 100.20m));

        Trade sent = await Sent(trade.Id);
        Assert.That((sent.ActiveStop, sent.StopInForce, sent.BreakevenStop), Is.EqualTo((100.20m, true, (decimal?)100.11m)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(100.20m));
    }

    // Stop of the trade farther than the breakeven: the mark is taken off without a request.
    [Test]
    public async Task A_stop_of_the_idea_farther_than_the_breakeven_is_kept_and_nothing_goes()
    {
        await _bench.Worker();
        Trade trade = await Protected(Breakeven);
        await Watching();
        _bench.Bybit.Price(Pair, 100.30m);
        await Poll.Until("the stop is at the breakeven", async () => (await _bench.Read(trade.Id)).BreakevenAt is not null);
        int stops = _bench.CallsOf("trading-stop");

        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 99.50m));

        Trade kept = await Sent(trade.Id);
        Assert.Multiple(() =>
        {
            Assert.That((kept.Stop, kept.ActiveStop), Is.EqualTo((99.50m, 100.11m)));
            Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(100.11m));
            Assert.That(_bench.CallsOf("trading-stop"), Is.EqualTo(stops), "nothing goes to Bybit");
        });
    }

    // Spec «Безубыток после смены стопа идеи».
    [Test]
    public async Task The_breakeven_moves_after_the_stop_of_the_idea_changed()
    {
        await _bench.Worker();
        Trade trade = await Protected(Breakeven);
        await Watching();
        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 99.50m));
        await Sent(trade.Id);

        _bench.Bybit.Price(Pair, 100.30m);

        await Poll.Until("the stop is at the breakeven", async () => (await _bench.Read(trade.Id)).BreakevenAt is not null);
        Trade moved = await _bench.Read(trade.Id);
        Assert.That((moved.ActiveStop, moved.Stop), Is.EqualTo((100.11m, 99.50m)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(100.11m));
    }

    // Change hand-stop-over-loss-limit, task 3.3: a stop set by hand beyond the limit of the loss goes to Bybit as typed.
    [Test]
    public async Task A_stop_set_by_hand_beyond_the_limit_goes_to_Bybit_as_typed()
    {
        await _bench.Worker();
        Trade trade = await Entered("XPINUSDT", EntrySide.Long, 100m, ideaStop: null, limit: 3m);
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "XPINUSDT")!.Stop, Is.EqualTo(97m));

        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 95m));

        Trade sent = await Sent(trade.Id);
        Assert.That((sent.Stop, sent.StopSource), Is.EqualTo((95m, StopSource.Hand)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "XPINUSDT")!.Stop, Is.EqualTo(95m));
    }

    // Spec trade-risk «Смена предела потери у открытых сделок», «Стоп руками»: the new limit counts the other trade anew, the
    // stop by hand stays and nothing goes to Bybit for it.
    [Test]
    public async Task A_new_limit_leaves_a_stop_set_by_hand_and_counts_the_other_trades()
    {
        await _bench.Worker();
        Trade byHand = await Entered("XPINUSDT", EntrySide.Long, 100m, ideaStop: null, limit: 3m);
        Trade other = await Entered("LABUSDT", EntrySide.Long, 100m, ideaStop: null, limit: 3m);
        await _bench.Sender.Send(new SetTradeHandStopCommand(byHand.Id, 95m));
        await Sent(byHand.Id);
        int stops = _bench.Bybit.CallsNow().Count(call => call.Call == "trading-stop" && call.Symbol == "XPINUSDT");

        await Limit(2m);

        Trade counted = await Counted(other.Id, 2m);
        await Poll.Until("the trade by hand keeps the new limit", async () => (await _bench.Read(byHand.Id)).LossLimit == 2m);
        Trade kept = await _bench.Read(byHand.Id);
        Assert.Multiple(() =>
        {
            Assert.That((counted.Stop, counted.StopSource), Is.EqualTo((98m, StopSource.Limit)));
            Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "LABUSDT")!.Stop, Is.EqualTo(98m));
            Assert.That((kept.Stop, kept.StopSource, kept.StopMoved), Is.EqualTo((95m, StopSource.Hand, false)));
            Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "XPINUSDT")!.Stop, Is.EqualTo(95m));
            Assert.That(_bench.Bybit.CallsNow().Count(call => call.Call == "trading-stop" && call.Symbol == "XPINUSDT"), Is.EqualTo(stops), "no request for the stop by hand");
        });
    }

    // Spec trade-risk «Вернули к пределу»: the stop back at «Риск» goes to Bybit.
    [Test]
    public async Task The_stop_back_at_the_risk_goes_to_Bybit()
    {
        await _bench.Worker();
        Trade trade = await Entered("XPINUSDT", EntrySide.Long, 100m, ideaStop: 95, limit: 3m);
        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 93m));
        await Sent(trade.Id);
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "XPINUSDT")!.Stop, Is.EqualTo(93m));

        await _bench.Sender.Send(new DropTradeHandStopCommand(trade.Id));

        Trade sent = await Sent(trade.Id);
        Assert.That((sent.Stop, sent.StopSource), Is.EqualTo((97m, StopSource.Limit)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "XPINUSDT")!.Stop, Is.EqualTo(97m));
    }

    // Spec trade-profit-protection «Стоп руками дальше предела и безубыток».
    [Test]
    public async Task A_stop_set_by_hand_beyond_the_limit_gives_way_to_the_breakeven_on_Bybit()
    {
        await _bench.Worker();
        await Limit(3m);
        Trade trade = await Protected(Breakeven);
        await Watching();
        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 95m));
        await Sent(trade.Id);
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(95m));

        _bench.Bybit.Price(Pair, 100.30m);

        await Poll.Until("the stop is at the breakeven", async () => (await _bench.Read(trade.Id)).BreakevenAt is not null);
        Trade moved = await _bench.Read(trade.Id);
        Assert.That((moved.ActiveStop, moved.Stop, moved.StopSource), Is.EqualTo((100.11m, 95m, StopSource.Hand)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(100.11m));
    }

    // The trade with its new stop on the exchange: the mark to send is off.
    private async Task<Trade> Sent(Guid id)
    {
        await Poll.Until($"the new stop of trade {id} is sent", async () => await _bench.Read(id) is { StopMoved: false });
        return await _bench.Read(id);
    }
}
