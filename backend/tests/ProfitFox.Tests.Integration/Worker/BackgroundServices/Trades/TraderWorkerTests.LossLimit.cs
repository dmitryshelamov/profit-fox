using Microsoft.Extensions.DependencyInjection;

using ProfitFox.Application.Commands.Trades.CloseTrade;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Integration.Application.Commands.Trades;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Trades;

/// <summary>
///     Change apply-loss-limit-to-open-trades, tasks 5.1 to 5.3 (design.md, decisions 3 and 4; spec trade-risk «Смена предела
///     потери у открытых сделок», «Пересчитанный стоп на бирже», «Сделка за новым пределом»): the trading Worker brings the
///     stop of every trade waiting for its entry or open to the limit of the loss of the settings, puts the new stop on
///     <see cref="Exchange.FakeBybit" /> nearer or farther than the one there, and closes by the market a trade whose new stop
///     the price has passed — by the price at the moment of the send.
/// </summary>
public sealed partial class TraderWorkerTests
{
    // 5.1, spec «Предел сузили»: one ChangeAsync counts the trade anew, and the stop is on Bybit.
    [Test]
    public async Task A_narrower_limit_takes_the_stop_of_an_open_trade_to_it_on_Bybit()
    {
        await _bench.Worker();
        Trade trade = await Entered("XPINUSDT", EntrySide.Long, 100m, ideaStop: 85, limit: 10m);
        Assert.That((trade.Stop, trade.StopSource, trade.LossLimit), Is.EqualTo((90m, StopSource.Limit, (decimal?)10m)));

        await Limit(3m);

        Trade counted = await Counted(trade.Id, 3m);
        Assert.That((counted.Stop, counted.StopSource, counted.State), Is.EqualTo((97m, StopSource.Limit, TradeState.Open)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "XPINUSDT")!.Stop, Is.EqualTo(97m));
    }

    // 5.1: without the rules of the pair the trade waits, and is counted once they come.
    [Test]
    public async Task Without_the_rules_of_the_pair_the_trade_keeps_its_stop_until_they_come()
    {
        await _bench.Worker();
        Trade trade = await Entered("XPINUSDT", EntrySide.Long, 100m, ideaStop: 85, limit: 10m);
        _bench.Bybit.RulesHidden.Add("XPINUSDT");

        await Limit(3m);
        await Poll.Until("the Worker asked for the rules of the pair", () => Task.FromResult(_bench.Bybit.CallsNow().Count(call => call.Call == "instruments-info" && call.Symbol == "XPINUSDT") >= 2));

        Trade kept = await _bench.Read(trade.Id);
        Assert.That((kept.Stop, kept.LossLimit, kept.StopMoved), Is.EqualTo((90m, (decimal?)10m, false)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "XPINUSDT")!.Stop, Is.EqualTo(90m));

        _bench.Bybit.RulesHidden.Remove("XPINUSDT");
        Assert.That((await Counted(trade.Id, 3m)).Stop, Is.EqualTo(97m));
    }

    // 5.1, spec «Сделка ждёт входа»: the stop counted anew goes with the entry.
    [Test]
    public async Task A_trade_waiting_for_its_entry_enters_with_the_stop_of_the_new_limit()
    {
        await _bench.Pretend();
        _bench.Bybit.Pair("XPINUSDT", 100m);
        await Limit(10m);
        Trade trade = await _bench.Enter(await _bench.Idea("XPINUSDT", EntrySide.Long, 100, 85, null));
        Assert.That((trade.State, trade.Stop), Is.EqualTo((TradeState.Pending, 90m)));
        await Limit(3m);

        await _bench.Forget();
        await _bench.Worker();

        Trade open = await _bench.Until(trade.Id, TradeState.Open);
        Assert.That((open.Stop, open.LossLimit, open.StopMoved), Is.EqualTo((97m, (decimal?)3m, false)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "XPINUSDT")!.Stop, Is.EqualTo(97m));
    }

    // 5.1, spec «Сделка ждёт входа»: an entry already at Bybit took the stop of before with it, so the stop of a wider limit
    // goes once the trade is open.
    [Test]
    public async Task A_wider_limit_while_the_entry_is_at_Bybit_with_the_old_stop_puts_the_new_stop_once_the_trade_opens()
    {
        await _bench.Pretend();
        _bench.Bybit.Pair("XPINUSDT", 100m);
        await Limit(3m);
        Trade trade = await _bench.Enter(await _bench.Idea("XPINUSDT", EntrySide.Long, 100, 85, null));
        TradeOrder entry = (await _bench.Orders(trade.Id)).Single();
        await _bench.Trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Put(entry with { Status = TradeOrderStatus.Sent, Attempts = 1 });
            return true;
        }, null, CancellationToken.None);
        _bench.Main.Holds("XPINUSDT", TradeSide.Long, 1m, 100m);
        _bench.Bybit.StopByHand(TradeBench.MainKey, "XPINUSDT", 97m);
        await Limit(10m);

        await _bench.Forget();
        await _bench.Worker();
        await Poll.Until("the waiting trade is counted by 10 %", async () => (await _bench.Read(trade.Id)).LossLimit == 10m);
        Trade pending = await _bench.Read(trade.Id);
        Assert.That((pending.State, pending.Stop, pending.StopMoved), Is.EqualTo((TradeState.Pending, 90m, true)));
        await Poll.Until("the account is on the stream", async () => await _bench.Feed() == "stream");
        _bench.Bybit.Tell(TradeBench.MainKey, new ExchangeFill("x-entry", "XPINUSDT", entry.LinkId, TradeSide.Long, 100m, 1m, 0.055m, ExchangeFillType.Trade, ExchangeStopType.None, DateTimeOffset.UtcNow));

        Trade open = await Counted(trade.Id, 10m);
        Assert.That((open.State, open.Stop), Is.EqualTo((TradeState.Open, 90m)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "XPINUSDT")!.Stop, Is.EqualTo(90m));
    }

    // 5.2, spec «Предел расширили до стопа идеи»: a stop farther than the one on Bybit goes too.
    [Test]
    public async Task A_wider_limit_takes_the_stop_back_to_the_stop_of_the_idea_on_Bybit()
    {
        await _bench.Worker();
        Trade trade = await Entered("LABUSDT", EntrySide.Short, 100m, ideaStop: 108, limit: 3m);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((103m, StopSource.Limit)));

        await Limit(10m);

        Trade counted = await Counted(trade.Id, 10m);
        Assert.That((counted.Stop, counted.StopSource, counted.State), Is.EqualTo((108m, StopSource.Idea, TradeState.Open)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "LABUSDT")!.Stop, Is.EqualTo(108m));
    }

    // 5.2, spec «Шорт уже в минусе больше предела».
    [Test]
    public async Task A_short_whose_new_stop_the_price_has_passed_closes_by_the_market_by_the_limit_of_the_loss()
    {
        await _bench.Worker();
        Trade trade = await Entered("NESUSDT", EntrySide.Short, 0.3133m, ideaStop: null, limit: 10m, tick: 0.0001m, step: 1m);
        Assert.That(trade.Stop, Is.EqualTo(0.3446m));
        _bench.Bybit.Price("NESUSDT", 0.3290m);

        await Limit(3m);

        Trade closed = await _bench.Until(trade.Id, TradeState.Closed);
        Assert.That((closed.CloseReason, closed.Stop, closed.StopMoved), Is.EqualTo(((TradeCloseReason?)TradeCloseReason.LossLimit, 0.3226m, false)));
        Assert.That(_bench.Bybit.OrdersOf(TradeBench.MainKey).Count(order => order.Request.ReduceOnly), Is.EqualTo(1));
    }

    // 5.2, spec «Цена вернулась до постановки»: the price at the send decides, not the price at the save.
    [Test]
    public async Task A_price_back_on_the_side_of_the_loss_before_the_send_puts_the_stop_and_the_trade_stays_open()
    {
        WorkerHost worker = await _bench.Worker();
        Trade trade = await Entered("NESUSDT", EntrySide.Short, 0.3133m, ideaStop: null, limit: 10m, tick: 0.0001m, step: 1m);
        await _bench.Stop(worker);
        _bench.Bybit.Price("NESUSDT", 0.3290m);
        await Limit(3m);
        _bench.Bybit.Price("NESUSDT", 0.3150m);

        await _bench.Worker("trader-2");

        Trade counted = await Counted(trade.Id, 3m);
        Assert.That((counted.State, counted.Stop), Is.EqualTo((TradeState.Open, 0.3226m)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "NESUSDT")!.Stop, Is.EqualTo(0.3226m));
    }

    // 5.2, spec «Стоп в безубытке»: the trade keeps the stop counted anew, the breakeven stays on Bybit.
    [Test]
    public async Task A_trade_with_its_stop_at_the_breakeven_keeps_it_on_Bybit_and_remembers_the_new_stop()
    {
        await _bench.Worker();
        Trade trade = await Protected(Breakeven);
        await Watching();
        _bench.Bybit.Price(Pair, 100.30m);
        await Poll.Until("the stop is at the breakeven", async () => (await _bench.Read(trade.Id)).BreakevenAt is not null);
        int stops = _bench.CallsOf("trading-stop");

        await Limit(1m);

        Trade counted = await Counted(trade.Id, 1m);
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.Multiple(() =>
        {
            Assert.That((counted.Stop, counted.StopSource, counted.BreakevenStop, counted.ActiveStop), Is.EqualTo((99m, StopSource.Limit, (decimal?)100.11m, 100.11m)));
            Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, Pair)!.Stop, Is.EqualTo(100.11m));
            Assert.That(_bench.CallsOf("trading-stop"), Is.EqualTo(stops), "nothing goes to Bybit");
        });
    }

    // 5.2, spec «Сделка закрывается»: its stop stays.
    [Test]
    public async Task A_trade_that_closes_is_not_counted_anew()
    {
        await _bench.Worker();
        Trade trade = await Entered("XPINUSDT", EntrySide.Long, 100m, ideaStop: 85, limit: 10m);
        var lost = new ExchangeAnswer(ExchangeAnswerKind.Temporary, null, "no answer");
        _bench.Main.Answer("order-create", lost, lost, lost, lost, lost, lost, lost, lost, lost, lost);
        await _bench.Sender.Send(new CloseTradeCommand(trade.Id));
        await _bench.Until(trade.Id, TradeState.Closing);

        await Limit(3m);
        await Task.Delay(TimeSpan.FromSeconds(2));

        Trade closing = await _bench.Read(trade.Id);
        Assert.That((closing.State, closing.Stop, closing.LossLimit, closing.StopMoved), Is.EqualTo((TradeState.Closing, 90m, (decimal?)10m, false)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "XPINUSDT")!.Stop, Is.EqualTo(90m));
    }

    // 5.3: refusals of the stop counted anew are counted as the guard counts them, and the last closes «без стопа».
    [Test]
    public async Task Refusals_of_the_stop_counted_anew_close_the_trade_without_a_stop_after_its_attempts()
    {
        await _bench.Worker();
        Trade trade = await Entered("LABUSDT", EntrySide.Short, 100m, ideaStop: 108, limit: 3m);
        var refused = new ExchangeAnswer(ExchangeAnswerKind.Refused, "10001", "StopLoss set for Sell position should greater base_price");
        _bench.Main.Answer("trading-stop", refused, refused, refused);

        await Limit(10m);

        Trade closed = await _bench.Until(trade.Id, TradeState.Closed);
        Assert.That((closed.CloseReason, closed.Stop, closed.StopFailures), Is.EqualTo(((TradeCloseReason?)TradeCloseReason.NoStop, 108m, 3)));
    }

    [Test]
    public async Task One_refusal_of_the_stop_counted_anew_is_tried_again_and_the_stop_goes()
    {
        await _bench.Worker();
        Trade trade = await Entered("LABUSDT", EntrySide.Short, 100m, ideaStop: 108, limit: 3m);
        _bench.Main.Answer("trading-stop", new ExchangeAnswer(ExchangeAnswerKind.Refused, "10001", "params error"));

        await Limit(10m);

        Trade counted = await Counted(trade.Id, 10m);
        Assert.That((counted.State, counted.StopFailures), Is.EqualTo((TradeState.Open, 0)));
        Assert.That(_bench.Bybit.PositionOf(TradeBench.MainKey, "LABUSDT")!.Stop, Is.EqualTo(108m));
    }

    // The pair at the price, the limit of the loss of the settings, and a trade of 100 USDT entered by an idea at the price.
    private async Task<Trade> Entered(string symbol, EntrySide side, decimal price, double? ideaStop, decimal limit, decimal tick = 0.01m, decimal step = 0.1m)
    {
        _bench.Bybit.Pair(symbol, price, step: step, minQuantity: step, tick: tick);
        await Limit(limit);
        Trade trade = await _bench.Enter(await _bench.Idea(symbol, side, (double)price, ideaStop, null));
        return await _bench.Until(trade.Id, TradeState.Open);
    }

    private async Task Limit(decimal percent)
    {
        ITradeSettingsRepository settings = _bench.Api.Services.GetRequiredService<ITradeSettingsRepository>();
        await settings.SaveAsync((await settings.GetAsync(CancellationToken.None)) with { MaxLossPercent = percent }, CancellationToken.None);
    }

    // The trade counted by the limit with its stop on the exchange.
    private async Task<Trade> Counted(Guid id, decimal percent)
    {
        await Poll.Until($"trade {id} is counted by {percent} % and its stop is sent", async () => await _bench.Read(id) is { StopMoved: false } read && read.LossLimit == percent);
        return await _bench.Read(id);
    }
}
