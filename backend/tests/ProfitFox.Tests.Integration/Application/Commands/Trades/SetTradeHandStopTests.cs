using Microsoft.Extensions.DependencyInjection;

using ProfitFox.Application.Commands.Trades.OpenTrade;
using ProfitFox.Application.Commands.Trades.SetTradeHandStop;
using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Tests.Integration.Application.Commands.Trades;

/// <summary>
///     Change edit-trade-stop-and-plan, task 3.1, as change hand-stop-over-loss-limit, task 3.1, rewrote it (design.md, decision
///     5; spec trade-risk «Стоп идеи сделки», «Проверка стопа идеи сделки»): the stop of one open trade set by hand stands as
///     typed — no limit of the settings cuts it —, a stop half the way to the liquidation or farther is refused at any limit,
///     the refusals carry the text for the owner; nothing goes to Bybit but the reading of the price and the rules of the pair.
/// </summary>
[NonParallelizable]
public sealed class SetTradeHandStopTests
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

    // Spec «Стоп ближе», «Стоп идеи сменили».
    [Test]
    public async Task A_nearer_stop_set_by_hand_is_the_stop_of_the_trade_marked_to_send_and_nothing_goes_to_Bybit()
    {
        (_, Trade trade) = await Opened();
        _bench.Bybit.Price("SOLUSDT", 238.10m);

        Trade set = await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 233.00m));

        Trade read = (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That((set.Stop, set.StopSource), Is.EqualTo((233.00m, StopSource.Hand)));
            Assert.That((read.Stop, read.StopSource, read.IdeaStop, read.StopMoved), Is.EqualTo((233.00m, StopSource.Hand, trade.IdeaStop, true)));
            Assert.That(_bench.Bybit.CallsNow().Select(call => call.Call), Has.None.EqualTo("trading-stop"));
        });
    }

    // Spec «Стоп дальше предела»: the limit 3 % of the click 237.40 is 230.28.
    [Test]
    public async Task A_stop_set_by_hand_beyond_the_limit_stands_as_typed()
    {
        (_, Trade trade) = await Opened();

        Trade set = await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 228.00m));

        Assert.That((set.Stop, set.StopSource, set.IdeaStop, set.LossLimit), Is.EqualTo((228.00m, StopSource.Hand, trade.IdeaStop, trade.LossLimit)));
    }

    // Spec «Идея не меняется».
    [Test]
    public async Task The_idea_its_other_trade_and_the_stop_of_the_idea_at_the_click_do_not_change()
    {
        (Idea idea, Trade trade) = await Opened();
        ExchangeAccount sub = await TradeBench.AddAccount(_bench.Services, "Суб", "key-sub", 104857322);
        Trade other = await TradeBench.Hold(_bench.Services, idea, sub, "open");

        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 233.00m));

        Idea journal = (await _bench.Services.GetRequiredService<IIdeaRepository>().FindAsync(idea.Id, CancellationToken.None))!;
        Trade otherRead = (await _trades.FindAsync(other.Id, CancellationToken.None))!;
        Trade read = (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That(journal.Stop, Is.EqualTo(idea.Stop));
            Assert.That((otherRead.Stop, otherRead.StopSource, otherRead.IdeaStop), Is.EqualTo((other.Stop, StopSource.Idea, other.IdeaStop)));
            Assert.That(read.IdeaStop, Is.EqualTo(trade.IdeaStop).And.Not.Null);
        });
    }

    // Spec «Стоп за ценой».
    [Test]
    public async Task A_stop_of_a_long_at_or_above_the_price_is_refused_and_nothing_changes()
    {
        (_, Trade trade) = await Opened();
        _bench.Bybit.Price("SOLUSDT", 236.00m);

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 236.50m)));

        Trade read = (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That(refused!.Message, Is.EqualTo("Стоп лонга должен быть ниже цены 236."));
            Assert.That((read.Stop, read.StopSource, read.IdeaStop, read.StopMoved), Is.EqualTo((trade.Stop, trade.StopSource, trade.IdeaStop, false)));
        });
    }

    // Review of change edit-share-trade-stop-and-end, round 1: the stop is checked on the step of the pair, as it is stored —
    // the typed 235.995 is below the price 236, but on the step 0.01 it is 236.00, at the price.
    [Test]
    public async Task A_stop_of_a_long_that_goes_to_the_price_on_the_step_is_refused()
    {
        (_, Trade trade) = await Opened();
        _bench.Bybit.Price("SOLUSDT", 236.00m);

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 235.995m)));

        Trade read = (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
        Assert.That(refused!.Message, Is.EqualTo("Стоп лонга должен быть ниже цены 236."));
        Assert.That((read.Stop, read.StopSource, read.StopMoved), Is.EqualTo((trade.Stop, trade.StopSource, false)));
    }

    // Spec «Предела нет, стоп у ликвидации».
    [Test]
    public async Task Without_a_limit_a_stop_half_the_way_to_the_liquidation_is_refused_and_a_nearer_one_stands()
    {
        (_, Trade trade) = await Opened();
        ITradeSettingsRepository settings = _bench.Services.GetRequiredService<ITradeSettingsRepository>();
        await settings.SaveAsync(TradeBench.Limits with { MaxLossPercent = null }, CancellationToken.None);

        // Leverage 3×: half the way to the liquidation is 16.67 % below the click 237.40, about 197.83.
        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 197.00m)));
        Trade set = await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 220.00m));

        Assert.Multiple(() =>
        {
            Assert.That(refused!.Message, Is.EqualTo("Стоп должен быть ближе половины пути до ликвидации."));
            Assert.That((set.Stop, set.StopSource), Is.EqualTo((220.00m, StopSource.Hand)));
        });
    }

    // Spec «Предел есть, стоп у ликвидации»: the limit 3 %, the leverage 3×, the click 100 — 83 is refused, 84 stands.
    [Test]
    public async Task With_a_limit_a_stop_half_the_way_to_the_liquidation_is_refused_and_a_nearer_one_stands()
    {
        Trade trade = await OpenedAt100();

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 83m)));
        Trade kept = (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
        Trade set = await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 84m));

        Assert.Multiple(() =>
        {
            Assert.That(refused!.Message, Is.EqualTo("Стоп должен быть ближе половины пути до ликвидации."));
            Assert.That((kept.Stop, kept.StopSource, kept.StopMoved), Is.EqualTo((trade.Stop, trade.StopSource, false)));
            Assert.That((set.Stop, set.StopSource), Is.EqualTo((84m, StopSource.Hand)));
        });
    }

    [Test]
    public async Task Without_the_price_of_the_pair_the_stop_is_refused()
    {
        (_, Trade trade) = await Opened();
        _bench.Bybit.MarketUnavailable = true;

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 233.00m)));

        Assert.That(refused!.Message, Is.EqualTo("Цена пары неизвестна."));
    }

    [Test]
    public async Task The_same_stop_set_by_hand_is_taken_and_writes_nothing()
    {
        (_, Trade trade) = await Opened();
        await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 233.00m));
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Trade.StopMoved = false;
            return true;
        }, null, CancellationToken.None);

        Trade again = await _bench.Sender.Send(new SetTradeHandStopCommand(trade.Id, 233.00m));

        Assert.That((again.Stop, again.StopSource, (await _trades.FindAsync(trade.Id, CancellationToken.None))!.StopMoved), Is.EqualTo((233.00m, StopSource.Hand, false)));
    }

    // Spec «Сделка не открыта».
    [Test]
    public async Task A_trade_waiting_for_its_entry_refuses_and_an_unknown_one_is_not_found()
    {
        Idea idea = await _bench.Idea(left: TimeSpan.FromMinutes(30));
        Trade pending = await _bench.Sender.Send(new OpenTradeCommand(idea.Id, null, null));

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new SetTradeHandStopCommand(pending.Id, 233.00m)));

        Trade read = (await _trades.FindAsync(pending.Id, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That(refused!.Message, Is.EqualTo("Стоп меняется только у открытой сделки: эта ещё ждёт входа."));
            Assert.That((read.Stop, read.StopSource), Is.EqualTo((pending.Stop, pending.StopSource)));
            Assert.ThrowsAsync<KeyNotFoundException>(() => _bench.Sender.Send(new SetTradeHandStopCommand(Guid.NewGuid(), 233.00m)));
        });
    }

    private async Task<(Idea Idea, Trade Trade)> Opened()
    {
        Idea idea = await _bench.Idea(left: TimeSpan.FromMinutes(30));
        Trade trade = await _bench.Sender.Send(new OpenTradeCommand(idea.Id, null, null));
        return (idea, await Filled(trade, 237.40m));
    }

    // A long of XPINUSDT clicked at 100 with the stop at the limit 3 %, 97.
    private async Task<Trade> OpenedAt100()
    {
        _bench.Bybit.Pair("XPINUSDT", 100m, step: 0.1m, minQuantity: 0.1m, tick: 0.01m);
        Idea idea = await _bench.Idea("XPINUSDT", EntrySide.Long, 100, null, null, TimeSpan.FromMinutes(30));
        Trade trade = await Filled(await _bench.Sender.Send(new OpenTradeCommand(idea.Id, null, null)), 100m);
        Assert.That((trade.Stop, trade.StopSource, trade.Leverage), Is.EqualTo((97m, StopSource.Limit, 3)));
        return trade;
    }

    private async Task<Trade> Filled(Trade trade, decimal price)
    {
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("e1", book.Trade.Id, TradeSide.Long, price, book.Trade.Quantity, 0.05m, FillKind.Entry, null, DateTimeOffset.UtcNow));
            book.Trade.Apply(book.Fills);
            return true;
        }, ["e1"], CancellationToken.None);
        return (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
    }
}
