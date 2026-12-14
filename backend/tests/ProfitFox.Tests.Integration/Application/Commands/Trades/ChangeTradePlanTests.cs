using Microsoft.Extensions.DependencyInjection;

using ProfitFox.Application.Commands.Trades.ChangeTradePlan;
using ProfitFox.Application.Commands.Trades.OpenTrade;
using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Tests.Integration.Application.Commands.Trades;

/// <summary>
///     Change edit-trade-stop-and-plan, task 4.3 (design.md, decision 6; spec trade-profit-protection «План сделки», «Смена
///     рубежей сделки»): the plan of one open trade is written with its orders — the ones taken away marked to cancel, the new
///     ones to place — in one change; the settings of the risk stay, nothing goes to Bybit, and a refusal names its row.
/// </summary>
[NonParallelizable]
public sealed class ChangeTradePlanTests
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

    // Spec «Рубежи сделке без плана», «План сменил владелец».
    [Test]
    public async Task A_trade_without_a_plan_gets_a_level_to_place_and_the_settings_stay()
    {
        Trade trade = await Opened();
        TradeSettings before = await _bench.Services.GetRequiredService<ITradeSettingsRepository>().GetAsync(CancellationToken.None);
        int calls = Trading();

        Trade changed = await _bench.Sender.Send(new ChangeTradePlanCommand(trade.Id, [new ProfitLevel(2m, 50m)], 3m, 1m));

        TradeOrder level = (await Milestones(trade.Id)).Single();
        Assert.Multiple(async () =>
        {
            Assert.That(changed.Plan, Is.EqualTo(new ProfitPlan { Levels = [new ProfitLevel(2m, 50m)], TrailingTrigger = 3m, TrailingDistance = 1m }));
            Assert.That((level.Status, level.Price, level.Quantity, level.Level, level.CancelRequested), Is.EqualTo((TradeOrderStatus.Pending, (decimal?)242.15m, 0.2m, (int?)1, false)));
            Assert.That(await _bench.Services.GetRequiredService<ITradeSettingsRepository>().GetAsync(CancellationToken.None), Is.EqualTo(before));
            Assert.That(Trading(), Is.EqualTo(calls), "nothing goes to Bybit");
        });
    }

    // Spec «Рубеж сдвинут»: before the Worker, the old order is marked and the new one waits.
    [Test]
    public async Task A_moved_level_marks_the_old_order_and_writes_the_new_one()
    {
        Trade trade = await Opened();
        await _bench.Sender.Send(new ChangeTradePlanCommand(trade.Id, [new ProfitLevel(2m, 50m)], null, null));

        await _bench.Sender.Send(new ChangeTradePlanCommand(trade.Id, [new ProfitLevel(3m, 30m)], null, null));

        Assert.That((await Milestones(trade.Id)).Select(order => (order.Status, order.CancelRequested, order.Price, order.Quantity)), Is.EqualTo(new[]
        {
            (TradeOrderStatus.Pending, true, (decimal?)242.15m, 0.2m), (TradeOrderStatus.Pending, false, (decimal?)244.52m, 0.1m)
        }));
    }

    // Spec «Все рубежи убраны».
    [Test]
    public async Task Every_level_taken_away_marks_every_order()
    {
        Trade trade = await Opened();
        await _bench.Sender.Send(new ChangeTradePlanCommand(trade.Id, [new ProfitLevel(1m, 25m), new ProfitLevel(2m, 25m)], null, null));

        Trade changed = await _bench.Sender.Send(new ChangeTradePlanCommand(trade.Id, [], null, null));

        Assert.That(changed.Plan.Levels, Is.Empty);
        Assert.That((await Milestones(trade.Id)).All(order => order.CancelRequested), Is.True);
    }

    // Spec «Цена уже прошла рубеж»: the refusal names the row, and nothing is written.
    [Test]
    public async Task A_refused_plan_names_its_row_and_writes_nothing()
    {
        Trade trade = await Opened();
        _bench.Bybit.Price("SOLUSDT", 241.00m);

        TradeSettingsRequestException? refused = Assert.ThrowsAsync<TradeSettingsRequestException>(
            () => _bench.Sender.Send(new ChangeTradePlanCommand(trade.Id, [new ProfitLevel(2m, 50m), new ProfitLevel(1m, 30m)], null, null)));

        Assert.That(refused!.Problems.Select(problem => (problem.Field, problem.Code)), Is.EqualTo(new[] { ("levels[1]", "Passed") }));
        Assert.That((await _trades.FindAsync(trade.Id, CancellationToken.None))!.Plan, Is.EqualTo(ProfitPlan.None));
        Assert.That(await Milestones(trade.Id), Is.Empty);
    }

    // Spec «Сделка не открыта».
    [Test]
    public async Task A_trade_waiting_for_its_entry_refuses()
    {
        Idea idea = await _bench.Idea(left: TimeSpan.FromMinutes(30));
        Trade pending = await _bench.Sender.Send(new OpenTradeCommand(idea.Id, null, null));

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new ChangeTradePlanCommand(pending.Id, [new ProfitLevel(2m, 50m)], null, null)));

        Assert.That(refused!.Message, Is.EqualTo("План меняется только у открытой сделки: эта ещё ждёт входа."));
    }

    private async Task<Trade> Opened()
    {
        Idea idea = await _bench.Idea(left: TimeSpan.FromMinutes(30));
        Trade trade = await _bench.Sender.Send(new OpenTradeCommand(idea.Id, null, null));
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("e1", book.Trade.Id, TradeSide.Long, 237.40m, book.Trade.Quantity, 0.05m, FillKind.Entry, null, DateTimeOffset.UtcNow));
            book.Trade.Apply(book.Fills);
            book.Put(book.Orders.Single(order => order.Number == 1) with { Status = TradeOrderStatus.Filled });
            return true;
        }, ["e1"], CancellationToken.None);
        return (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
    }

    private async Task<IReadOnlyList<TradeOrder>> Milestones(Guid id)
    {
        TradeBook book = (await _trades.ChangeAsync(id, null, _ => false, null, CancellationToken.None))!;
        return [.. book.Orders.Where(order => order.Purpose == TradeOrderPurpose.Milestone).OrderBy(order => order.Number)];
    }

    private int Trading()
    {
        return _bench.Bybit.CallsNow().Count(call => call.Call is "order-create" or "order-cancel" or "trading-stop");
    }
}
