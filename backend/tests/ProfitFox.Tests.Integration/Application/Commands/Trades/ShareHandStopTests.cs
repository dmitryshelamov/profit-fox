using ProfitFox.Application.Commands.Trades.DropTradeHandStop;
using ProfitFox.Application.Commands.Trades.SetTradeHandStop;
using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Trades;

using Microsoft.Extensions.DependencyInjection;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Application.Commands.Trades;

/// <summary>
///     Change edit-share-trade-stop-and-end, tasks 2.2 and 2.3 (design.md, decision 1; spec idea-trades «Стоп сделки по акции
///     руками»): «Сохранить стоп» and «Вернуть к риску» of a trade on a share check the stop by the last price of the share at
///     the broker, put it on the step of the price of the share, and take the limit of the loss of the set of T-Invest; the
///     command sends nothing to the broker — the guard of the trading Worker moves the stop-loss.
/// </summary>
[NonParallelizable]
public sealed class ShareHandStopTests
{
    private ShareCommandBench _bench = null!;

    [SetUp]
    public async Task Start()
    {
        _bench = await ShareCommandBench.Start();
    }

    [TearDown]
    public async Task Stop()
    {
        await _bench.DisposeAsync();
    }

    // Spec «Стоп ближе у акции».
    [Test]
    public async Task A_nearer_stop_of_a_share_is_the_stop_of_the_trade_by_hand_and_nothing_goes_to_the_broker()
    {
        Trade trade = await _bench.Open();

        Trade set = await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 68.00m));

        Trade read = await _bench.Read(trade.Id);
        Assert.Multiple(() =>
        {
            Assert.That((set.Stop, set.StopSource), Is.EqualTo((68.00m, StopSource.Hand)));
            Assert.That((read.Stop, read.StopSource, read.IdeaStop, read.StopMoved), Is.EqualTo((68.00m, StopSource.Hand, (decimal?)67.70m, true)));
            Assert.That(_bench.Broker.Calls, Is.EqualTo(new[] { "LastPriceAsync" }), "only the price is read");
        });
    }

    // Spec «Стоп дальше у акции».
    [Test]
    public async Task A_farther_stop_of_a_share_stands_as_typed()
    {
        Trade trade = await _bench.Open();

        Trade set = await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 67.00m));

        Assert.That((set.Stop, set.StopSource), Is.EqualTo((67.00m, StopSource.Hand)));
    }

    // Spec «Стоп акции за ценой».
    [Test]
    public async Task A_stop_of_a_long_of_a_share_above_its_last_price_is_refused_and_nothing_changes()
    {
        Trade trade = await _bench.Open();
        _bench.Broker.Prices[ShareCommandBench.Uid] = 68.10m;

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 68.20m)));

        Trade read = await _bench.Read(trade.Id);
        Assert.That(refused!.Message, Is.EqualTo("Стоп лонга должен быть ниже цены 68.1."));
        Assert.That((read.Stop, read.StopSource, read.StopMoved), Is.EqualTo((67.70m, StopSource.Idea, false)));
    }

    // Review, round 1: the stop is checked against the price on the step of the share, as it is stored — the typed 68.03 is
    // below the price 68.04, but on the step 0.05 it is 68.05, above it, and the guard would close the trade by the stop.
    [Test]
    public async Task A_stop_of_a_long_of_a_share_that_goes_above_the_price_on_the_step_is_refused()
    {
        Trade trade = await _bench.Open();
        _bench.Broker.Prices[ShareCommandBench.Uid] = 68.04m;

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 68.03m)));

        Trade read = await _bench.Read(trade.Id);
        Assert.That(refused!.Message, Is.EqualTo("Стоп лонга должен быть ниже цены 68.04."));
        Assert.That((read.Stop, read.StopSource, read.StopMoved), Is.EqualTo((67.70m, StopSource.Idea, false)));
    }

    // Spec «Стоп акции на шаг цены».
    [Test]
    public async Task A_stop_of_a_share_goes_on_the_step_of_its_price()
    {
        Trade trade = await _bench.Open();

        Trade set = await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 68.02m));

        Assert.That(set.Stop, Is.EqualTo(68.00m));
    }

    // Design.md, decisions of the session: a share is never taken without its price or its step.
    [Test]
    public async Task Without_the_price_of_the_share_at_the_broker_the_stop_is_refused()
    {
        Trade trade = await _bench.Open();
        _bench.Broker.Prices.Remove(ShareCommandBench.Uid);

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 68.00m)));

        Assert.That(refused!.Message, Is.EqualTo("Цена акции у брокера неизвестна."));
        Assert.That((await _bench.Read(trade.Id)).Stop, Is.EqualTo(67.70m));
    }

    // Spec «Стоп сделки по акции не открытой».
    [TestCase("pending", "Стоп меняется только у открытой сделки: эта ещё ждёт входа.")]
    [TestCase("closing", "Сделка уже закрывается.")]
    [TestCase("closed", "Сделка уже закрыта.")]
    [TestCase("cancelled", "Сделка уже закрыта.")]
    public async Task A_trade_on_a_share_not_open_refuses_the_stop_by_hand_and_the_return_to_the_risk(string state, string reason)
    {
        Trade trade = await _bench.Open(state);

        TradeConflictException? stop = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 68.00m)));
        TradeConflictException? risk = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new DropTradeHandStopCommand(trade.Id)));

        Trade read = await _bench.Read(trade.Id);
        Assert.That((stop!.Message, risk!.Message), Is.EqualTo((reason, reason)));
        Assert.That((read.Stop, read.StopSource, read.StopMoved), Is.EqualTo((67.70m, StopSource.Idea, false)));
        Assert.That(_bench.Broker.Calls, Has.None.EqualTo("CancelStopOrderAsync").And.None.EqualTo("PostStopOrderAsync"));
    }

    // Spec «Вернули к риску Т-Инвест». The limit 0.5 % of the click 68.40 is 68.058; the stop of a long at the limit goes on the
    // step of the price toward the price, as at the entry (design.md, decision 1; «Открыто после применения»): 68.10.
    [Test]
    public async Task The_return_to_the_risk_of_a_share_takes_the_limit_of_the_set_of_T_Invest()
    {
        await _bench.Services.GetRequiredService<ITradeSettingsRepository>().SaveAsync(MarketExchange.TInvest, new TradeSettings { MaxLossPercent = 0.5m }, CancellationToken.None);
        await _bench.Services.GetRequiredService<ITradeSettingsRepository>().SaveAsync(MarketExchange.Bybit, new TradeSettings { MaxLossPercent = 3m, Leverage = 3 }, CancellationToken.None);
        Trade trade = await _bench.Open();
        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 67.00m));

        Trade back = await _bench.Sender.Send(new DropTradeHandStopCommand(trade.Id));

        Trade read = await _bench.Read(trade.Id);
        Assert.Multiple(() =>
        {
            Assert.That((back.Stop, back.StopSource, back.LossLimit), Is.EqualTo((68.10m, StopSource.Limit, (decimal?)0.5m)));
            Assert.That((read.Stop, read.StopSource, read.StopMoved), Is.EqualTo((68.10m, StopSource.Limit, true)));
        });
    }

    // Spec trade-risk «Вернуть стоп к риску»: without a limit of T-Invest the stop of the idea on the step of the share.
    [Test]
    public async Task Without_a_limit_of_T_Invest_the_return_to_the_risk_takes_the_stop_of_the_idea_on_the_step()
    {
        await _bench.Services.GetRequiredService<ITradeSettingsRepository>().SaveAsync(MarketExchange.TInvest, new TradeSettings(), CancellationToken.None);
        await _bench.Services.GetRequiredService<ITradeSettingsRepository>().SaveAsync(MarketExchange.Bybit, new TradeSettings { MaxLossPercent = 3m, Leverage = 3 }, CancellationToken.None);
        Trade trade = await _bench.Open(ideaStop: 67.72m);
        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 67.00m));

        Trade back = await _bench.Sender.Send(new DropTradeHandStopCommand(trade.Id));

        Assert.That((back.Stop, back.StopSource), Is.EqualTo((67.70m, StopSource.Idea)));
    }
}
