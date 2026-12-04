using Dapper;

using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using ProfitFox.Application.Commands.Trades.AddToTrade;
using ProfitFox.Application.Contracts.Trades;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Queries.Trades;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Integration.Application.Commands.Trades;

/// <summary>
///     Change add-to-trade, task 3.1 (design.md, decision 2): the count of an add and the add on data read anew from the base
///     and from <see cref="Exchange.FakeBybit" />; the add writes its order waiting to be sent and sends nothing to the exchange.
/// </summary>
[NonParallelizable]
public sealed class AddToTradeTests
{
    private TradeBench _bench = null!;

    [SetUp]
    public async Task Start()
    {
        _bench = await TradeBench.Start();
        await _bench.Services.GetRequiredService<ITradeSettingsRepository>().SaveAsync(TradeBench.Limits with { MaxAmount = 300m }, CancellationToken.None);
    }

    [TearDown]
    public async Task Stop()
    {
        await _bench.DisposeAsync();
    }

    // Spec idea-trades «Расчёт добавки в плюсе».
    [Test]
    public async Task The_count_of_an_add_in_the_profit_passes_with_the_new_mean_and_the_stop_from_it()
    {
        Trade trade = await Open();
        _bench.Bybit.Price("BTCUSDT", 105000m);

        AddPreviewInternal preview = await _bench.Sender.Send(new PreviewAddQuery(trade.Id, 105m));

        AddCalculation count = preview.Calculation;
        Assert.Multiple(() =>
        {
            Assert.That(count.Passed, Is.True, string.Join("; ", count.Checks.Where(check => !check.Passed).Select(check => check.Text)));
            Assert.That((count.Quantity, count.AmountAfter, count.AverageAfter), Is.EqualTo((0.001m, 205m, (decimal?)102500m)));
            Assert.That((count.StopAfter, count.StopSourceAfter), Is.EqualTo((99425m, StopSource.Limit)));
            Assert.That(preview.Free, Is.EqualTo(1250.40m));
            Assert.That(_bench.Bybit.Calls.Select(call => call.Call), Does.Not.Contain("order-create"));
        });
    }

    // Spec idea-trades «Добавка в плюсе»: before the Worker the add waits with its sum and the price of the click.
    [Test]
    public async Task An_add_writes_its_order_waiting_with_its_sum_and_the_price_of_the_click_and_sends_nothing()
    {
        Trade trade = await Open();
        _bench.Bybit.Price("BTCUSDT", 105000m);

        Trade added = await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 105m));

        TradeBook book = (await Trades.BookAsync(trade.Id, CancellationToken.None))!;
        TradeOrder add = book.Orders.Single(order => order.Purpose == TradeOrderPurpose.Add);
        Assert.Multiple(() =>
        {
            Assert.That((added.AddedAmount, added.TotalAmount), Is.EqualTo((105m, 205m)));
            Assert.That((book.Trade.State, book.Trade.AddedAmount), Is.EqualTo((TradeState.Open, 105m)));
            Assert.That((add.Number, add.Status, add.Quantity, add.Amount, add.ClickPrice, add.AddSettled), Is.EqualTo((2, TradeOrderStatus.Pending, 0.001m, (decimal?)105m, (decimal?)105000m, false)));
            Assert.That(_bench.Bybit.Calls.Select(call => call.Call), Does.Not.Contain("order-create").And.Not.Contain("set-leverage"));
        });
    }

    // Spec idea-trades «Сделка не открыта».
    [Test]
    public async Task An_add_to_a_trade_waiting_for_its_entry_is_refused_and_writes_nothing()
    {
        Trade trade = TradeGenerator.Long(_bench.Main.Id, symbol: "BTCUSDT", quantity: 0.001m, clickPrice: 100000m, stop: 97000m, stopSource: StopSource.Limit, created: Now());
        await Trades.OpenAsync(trade, TradeGenerator.Order(trade, 1, TradeOrderPurpose.Entry), 5, 1000m, CancellationToken.None);

        TradeEntryRefusedException refused = Assert.ThrowsAsync<TradeEntryRefusedException>(() => _bench.Sender.Send(new AddToTradeCommand(trade.Id, 105m)))!;

        Assert.Multiple(async () =>
        {
            Assert.That(refused.Failed.Select(check => check.Text), Does.Contain("Добавка — только к открытой сделке"));
            Assert.That((await Trades.BookAsync(trade.Id, CancellationToken.None))!.Orders, Has.Count.EqualTo(1));
        });
    }

    // Spec idea-trades «Прошлая добавка не исполнилась».
    [Test]
    public async Task A_second_add_while_the_first_waits_is_refused()
    {
        Trade trade = await Open();
        _bench.Bybit.Price("BTCUSDT", 105000m);
        await _bench.Sender.Send(new AddToTradeCommand(trade.Id, 105m));

        TradeEntryRefusedException refused = Assert.ThrowsAsync<TradeEntryRefusedException>(() => _bench.Sender.Send(new AddToTradeCommand(trade.Id, 50m)))!;

        Assert.Multiple(async () =>
        {
            Assert.That(refused.Failed.Select(check => check.Text), Does.Contain("Прошлая добавка ещё не исполнилась"));
            Assert.That((await Trades.BookAsync(trade.Id, CancellationToken.None))!.Orders.Count(order => order.Purpose == TradeOrderPurpose.Add), Is.EqualTo(1));
        });
    }

    // Spec idea-trades «Стоп-кран».
    [Test]
    public async Task An_add_under_the_emergency_stop_is_refused()
    {
        Trade trade = await Open();
        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync("INSERT INTO trade_halt (id, halted_at, loss, limit_value) VALUES (1, now(), 52.10, 50)");
        }

        TradeEntryRefusedException refused = Assert.ThrowsAsync<TradeEntryRefusedException>(() => _bench.Sender.Send(new AddToTradeCommand(trade.Id, 105m)))!;

        Assert.That(refused.Failed.Select(check => check.Code), Does.Contain("halt"));
    }

    // Two adds at once: one order is written, the other is refused.
    [Test]
    public async Task Of_two_adds_at_once_one_is_written()
    {
        Trade trade = await Open();
        _bench.Bybit.Price("BTCUSDT", 105000m);

        Task<Trade>[] adds = [_bench.Sender.Send(new AddToTradeCommand(trade.Id, 105m)), _bench.Sender.Send(new AddToTradeCommand(trade.Id, 105m))];
        try
        {
            await Task.WhenAll(adds);
        }
        catch (TradeEntryRefusedException)
        {
        }

        TradeBook book = (await Trades.BookAsync(trade.Id, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That(adds.Count(add => add.IsCompletedSuccessfully), Is.EqualTo(1));
            Assert.That(book.Orders.Count(order => order.Purpose == TradeOrderPurpose.Add), Is.EqualTo(1));
            Assert.That(book.Trade.AddedAmount, Is.EqualTo(105m));
        });
    }

    [Test]
    public void An_add_to_no_trade_is_not_found()
    {
        Assert.ThrowsAsync<KeyNotFoundException>(() => _bench.Sender.Send(new AddToTradeCommand(Guid.NewGuid(), 105m)));
        Assert.ThrowsAsync<KeyNotFoundException>(() => _bench.Sender.Send(new PreviewAddQuery(Guid.NewGuid(), 105m)));
    }

    private ITradeRepository Trades => _bench.Services.GetRequiredService<ITradeRepository>();

    // A long BTCUSDT of 100 USDT at 3× entered at 100000, 0.001 of it, its stop 97000 by the limit of 3 %, open.
    private async Task<Trade> Open()
    {
        Trade trade = TradeGenerator.Long(_bench.Main.Id, symbol: "BTCUSDT", quantity: 0.001m, clickPrice: 100000m, stop: 97000m, stopSource: StopSource.Limit, lossLimit: 3m, target: null, created: Now());
        Assert.That(await Trades.OpenAsync(trade, TradeGenerator.Order(trade, 1, TradeOrderPurpose.Entry), 5, 1000m, CancellationToken.None), Is.Null);
        await Trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Put(book.Orders.Single() with { Status = TradeOrderStatus.Filled });
            book.Fills.Add(new TradeFill("e-1", trade.Id, TradeSide.Long, 100000m, 0.001m, 0.055m, FillKind.Entry, null, Now().AddSeconds(1)));
            book.Trade.Apply(book.Fills);
            return true;
        }, null, CancellationToken.None);
        return trade;
    }

    private static DateTimeOffset Now()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }
}
