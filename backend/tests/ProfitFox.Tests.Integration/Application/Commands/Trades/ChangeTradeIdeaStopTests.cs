using Microsoft.Extensions.DependencyInjection;

using ProfitFox.Application.Commands.Trades.ChangeTradeIdeaStop;
using ProfitFox.Application.Commands.Trades.OpenTrade;
using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Tests.Integration.Application.Commands.Trades;

/// <summary>
///     Change edit-trade-stop-and-plan, task 3.1 (design.md, decision 4; spec trade-risk «Стоп идеи сделки», «Проверка стопа
///     идеи сделки»): the stop of the idea of one open trade, the stop counted anew by the limit of the settings, the refusals
///     with the text for the owner; nothing goes to Bybit but the reading of the price and the rules of the pair.
/// </summary>
[NonParallelizable]
public sealed class ChangeTradeIdeaStopTests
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
    public async Task A_nearer_stop_of_the_idea_is_the_stop_of_the_trade_marked_to_send_and_nothing_goes_to_Bybit()
    {
        (_, Trade trade) = await Opened();
        _bench.Bybit.Price("SOLUSDT", 238.10m);

        TradeIdeaStopChange change = await _bench.Sender.Send(new ChangeTradeIdeaStopCommand(trade.Id, 233.00m));

        Trade read = (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That((change.Trade.Stop, change.Trade.StopSource, change.AtLimit), Is.EqualTo((233.00m, StopSource.Idea, false)));
            Assert.That((read.Stop, read.StopSource, read.IdeaStop, read.StopMoved), Is.EqualTo((233.00m, StopSource.Idea, (decimal?)233.00m, true)));
            Assert.That(_bench.Bybit.CallsNow().Select(call => call.Call), Has.None.EqualTo("trading-stop"));
        });
    }

    // Spec «Стоп дальше предела».
    [Test]
    public async Task A_stop_of_the_idea_beyond_the_limit_stands_at_the_limit_and_the_answer_says_so()
    {
        (_, Trade trade) = await Opened();

        TradeIdeaStopChange change = await _bench.Sender.Send(new ChangeTradeIdeaStopCommand(trade.Id, 228.00m));

        Assert.That((change.Trade.Stop, change.Trade.StopSource, change.Trade.IdeaStop, change.AtLimit), Is.EqualTo((230.28m, StopSource.Limit, (decimal?)228.00m, true)));
    }

    // Spec «Идея не меняется».
    [Test]
    public async Task The_idea_and_its_stop_do_not_change()
    {
        (Idea idea, Trade trade) = await Opened();

        await _bench.Sender.Send(new ChangeTradeIdeaStopCommand(trade.Id, 233.00m));

        Idea journal = (await _bench.Services.GetRequiredService<IIdeaRepository>().FindAsync(idea.Id, CancellationToken.None))!;
        Assert.That(journal.Stop, Is.EqualTo(idea.Stop));
    }

    // Spec «Стоп за ценой».
    [Test]
    public async Task A_stop_of_a_long_at_or_above_the_price_is_refused_and_nothing_changes()
    {
        (_, Trade trade) = await Opened();
        _bench.Bybit.Price("SOLUSDT", 236.00m);

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new ChangeTradeIdeaStopCommand(trade.Id, 236.50m)));

        Trade read = (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That(refused!.Message, Is.EqualTo("Стоп лонга должен быть ниже цены 236."));
            Assert.That((read.Stop, read.IdeaStop, read.StopMoved), Is.EqualTo((trade.Stop, trade.IdeaStop, false)));
        });
    }

    // Spec «Предела нет, стоп у ликвидации».
    [Test]
    public async Task Without_a_limit_a_stop_half_the_way_to_the_liquidation_is_refused_and_a_nearer_one_stands()
    {
        (_, Trade trade) = await Opened();
        ITradeSettingsRepository settings = _bench.Services.GetRequiredService<ITradeSettingsRepository>();
        await settings.SaveAsync(TradeBench.Limits with { MaxLossPercent = null }, CancellationToken.None);

        // Leverage 3×: half the way to the liquidation is 16.67 % below the click 237.40, about 197.83.
        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new ChangeTradeIdeaStopCommand(trade.Id, 197.00m)));
        TradeIdeaStopChange change = await _bench.Sender.Send(new ChangeTradeIdeaStopCommand(trade.Id, 220.00m));

        Assert.Multiple(() =>
        {
            Assert.That(refused!.Message, Is.EqualTo("Стоп должен быть ближе половины пути до ликвидации."));
            Assert.That((change.Trade.Stop, change.Trade.StopSource, change.AtLimit), Is.EqualTo((220.00m, StopSource.Idea, false)));
        });
    }

    [Test]
    public async Task Without_the_price_of_the_pair_the_stop_is_refused()
    {
        (_, Trade trade) = await Opened();
        _bench.Bybit.MarketUnavailable = true;

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new ChangeTradeIdeaStopCommand(trade.Id, 233.00m)));

        Assert.That(refused!.Message, Is.EqualTo("Цена пары неизвестна."));
    }

    [Test]
    public async Task The_same_stop_of_the_idea_is_taken_and_writes_nothing()
    {
        (_, Trade trade) = await Opened();
        await _bench.Sender.Send(new ChangeTradeIdeaStopCommand(trade.Id, 233.00m));
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Trade.StopMoved = false;
            return true;
        }, null, CancellationToken.None);

        TradeIdeaStopChange again = await _bench.Sender.Send(new ChangeTradeIdeaStopCommand(trade.Id, 233.00m));

        Assert.That((again.Trade.Stop, (await _trades.FindAsync(trade.Id, CancellationToken.None))!.StopMoved), Is.EqualTo((233.00m, false)));
    }

    // Spec «Сделка не открыта».
    [Test]
    public async Task A_trade_waiting_for_its_entry_refuses_and_an_unknown_one_is_not_found()
    {
        Idea idea = await _bench.Idea(left: TimeSpan.FromMinutes(30));
        Trade pending = await _bench.Sender.Send(new OpenTradeCommand(idea.Id, null, null));

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new ChangeTradeIdeaStopCommand(pending.Id, 233.00m)));

        Assert.Multiple(() =>
        {
            Assert.That(refused!.Message, Is.EqualTo("Стоп меняется только у открытой сделки: эта ещё ждёт входа."));
            Assert.ThrowsAsync<KeyNotFoundException>(() => _bench.Sender.Send(new ChangeTradeIdeaStopCommand(Guid.NewGuid(), 233.00m)));
        });
    }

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
        return (idea, (await _trades.FindAsync(trade.Id, CancellationToken.None))!);
    }
}
