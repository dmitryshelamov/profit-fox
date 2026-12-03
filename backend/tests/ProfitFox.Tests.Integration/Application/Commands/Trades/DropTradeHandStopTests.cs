using Microsoft.Extensions.DependencyInjection;

using ProfitFox.Application.Commands.Trades.DropTradeHandStop;
using ProfitFox.Application.Commands.Trades.OpenManualTrade;
using ProfitFox.Application.Commands.Trades.OpenTrade;
using ProfitFox.Application.Commands.Trades.SetTradeHandStop;
using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Tests.Integration.Application.Commands.Trades;

/// <summary>
///     Change hand-stop-over-loss-limit, task 3.2 (design.md, decision 4; spec trade-risk «Вернуть стоп к риску»): «Вернуть к
///     риску» takes the stop set by hand of an open trade back to the rule of the entry with the limit of the settings now;
///     a trade without a stop by hand, not open, or whose new stop the price has passed refuses, and nothing changes; nothing
///     goes to Bybit but the reading of the price and the rules of the pair.
/// </summary>
[NonParallelizable]
public sealed class DropTradeHandStopTests
{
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

    // Spec «Вернули к пределу»: the stop of the idea at the click 95, the limit 3 % — 97, the stop by hand 93.
    [Test]
    public async Task A_stop_set_by_hand_goes_back_to_the_limit_marked_to_send_and_nothing_goes_to_Bybit()
    {
        Trade trade = await ByHand(ideaStop: 95, stop: 93m);
        int stops = _bench.Bybit.CallsNow().Count(call => call.Call == "trading-stop");

        Trade back = await _bench.Sender.Send(new DropTradeHandStopCommand(trade.Id));

        Trade read = (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That((back.Stop, back.StopSource), Is.EqualTo((97m, StopSource.Limit)));
            Assert.That((read.Stop, read.StopSource, read.LossLimit, read.StopMoved), Is.EqualTo((97m, StopSource.Limit, (decimal?)3m, true)));
            Assert.That(_bench.Bybit.CallsNow().Count(call => call.Call == "trading-stop"), Is.EqualTo(stops));
        });
    }

    // Spec «Вернули к стопу идеи».
    [Test]
    public async Task A_stop_set_by_hand_goes_back_to_the_stop_of_the_idea_nearer_than_the_limit()
    {
        Trade trade = await ByHand(ideaStop: 98, stop: 95m);

        Trade back = await _bench.Sender.Send(new DropTradeHandStopCommand(trade.Id));

        Assert.That((back.Stop, back.StopSource), Is.EqualTo((98m, StopSource.Idea)));
    }

    // Spec «Стопа руками нет».
    [Test]
    public async Task A_trade_without_a_stop_by_hand_or_not_open_refuses_and_an_unknown_one_is_not_found()
    {
        Trade trade = await Opened(ideaStop: 95);
        Idea idea = await _bench.Idea(left: TimeSpan.FromMinutes(30));
        Trade pending = await _bench.Sender.Send(new OpenTradeCommand(idea.Id, null, null));

        TradeConflictException? notByHand = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new DropTradeHandStopCommand(trade.Id)));
        TradeConflictException? notOpen = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new DropTradeHandStopCommand(pending.Id)));

        Trade read = (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That(notByHand!.Message, Is.EqualTo("У сделки нет стопа руками."));
            Assert.That(notOpen!.Message, Is.EqualTo("Стоп меняется только у открытой сделки: эта ещё ждёт входа."));
            Assert.That((read.Stop, read.StopSource, read.StopMoved), Is.EqualTo((trade.Stop, trade.StopSource, false)));
            Assert.ThrowsAsync<KeyNotFoundException>(() => _bench.Sender.Send(new DropTradeHandStopCommand(Guid.NewGuid())));
        });
    }

    // Spec «Цена за стопом риска».
    [Test]
    public async Task A_stop_of_the_risk_the_price_has_passed_is_refused_and_the_stop_by_hand_stays()
    {
        Trade trade = await ByHand(ideaStop: null, stop: 93m);
        _bench.Bybit.Price("XPINUSDT", 96m);

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new DropTradeHandStopCommand(trade.Id)));

        Trade read = (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That(refused!.Message, Is.EqualTo("Стоп по «Риску» 97 уже за ценой 96."));
            Assert.That((read.Stop, read.StopSource), Is.EqualTo((93m, StopSource.Hand)));
        });
    }

    [Test]
    public async Task Without_the_price_of_the_pair_the_stop_stays()
    {
        Trade trade = await ByHand(ideaStop: 95, stop: 93m);
        _bench.Bybit.MarketUnavailable = true;

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new DropTradeHandStopCommand(trade.Id)));

        Assert.That(refused!.Message, Is.EqualTo("Цена пары неизвестна."));
        Assert.That((await _trades.FindAsync(trade.Id, CancellationToken.None))!.StopSource, Is.EqualTo(StopSource.Hand));
    }

    [Test]
    public async Task Without_a_limit_and_a_stop_of_the_idea_there_is_nothing_to_go_back_to()
    {
        Trade trade = await ByHand(ideaStop: null, stop: 93m);
        await _bench.Services.GetRequiredService<ITradeSettingsRepository>().SaveAsync(TradeBench.Limits with { MaxLossPercent = null }, CancellationToken.None);

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new DropTradeHandStopCommand(trade.Id)));

        Assert.That(refused!.Message, Is.EqualTo("Предел потери не задан, а у идеи нет стопа: стоп вернуть не к чему."));
        Assert.That((await _trades.FindAsync(trade.Id, CancellationToken.None))!.StopSource, Is.EqualTo(StopSource.Hand));
    }

    // Change add-manual-trades, task 4.3 (design.md, decision 2): a trade by hand without a typed stop and without a limit.
    [Test]
    public async Task Without_a_limit_and_a_typed_stop_a_trade_by_hand_has_nothing_to_go_back_to()
    {
        _bench.Bybit.Pair("XPINUSDT", 100m, step: 0.1m, minQuantity: 0.1m, tick: 0.01m);
        Trade trade = await _bench.Sender.Send(new OpenManualTradeCommand("XPINUSDT", TradeSide.Long, null, 100m, null, null, null));
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("e1", book.Trade.Id, TradeSide.Long, 100m, book.Trade.Quantity, 0.05m, FillKind.Entry, null, DateTimeOffset.UtcNow));
            book.Trade.Apply(book.Fills);
            return true;
        }, ["e1"], CancellationToken.None);
        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 93m));
        await _bench.Services.GetRequiredService<ITradeSettingsRepository>().SaveAsync(TradeBench.Limits with { MaxLossPercent = null }, CancellationToken.None);

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new DropTradeHandStopCommand(trade.Id)));

        Assert.That(refused!.Message, Is.EqualTo("Предел потери не задан, а стопа при входе нет: стоп вернуть не к чему."));
        Assert.That((await _trades.FindAsync(trade.Id, CancellationToken.None))!.StopSource, Is.EqualTo(StopSource.Hand));
    }

    // A long of XPINUSDT clicked at 100 with the limit 3 % of the settings.
    private async Task<Trade> Opened(double? ideaStop)
    {
        _bench.Bybit.Pair("XPINUSDT", 100m, step: 0.1m, minQuantity: 0.1m, tick: 0.01m);
        Idea idea = await _bench.Idea("XPINUSDT", EntrySide.Long, 100, ideaStop, null, TimeSpan.FromMinutes(30));
        Trade trade = await _bench.Sender.Send(new OpenTradeCommand(idea.Id, null, null));
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("e1", book.Trade.Id, TradeSide.Long, 100m, book.Trade.Quantity, 0.05m, FillKind.Entry, null, DateTimeOffset.UtcNow));
            book.Trade.Apply(book.Fills);
            return true;
        }, ["e1"], CancellationToken.None);
        return (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
    }

    private async Task<Trade> ByHand(double? ideaStop, decimal stop)
    {
        Trade trade = await Opened(ideaStop);
        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, stop));
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Trade.StopMoved = false;
            return true;
        }, null, CancellationToken.None);
        return (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
    }
}
