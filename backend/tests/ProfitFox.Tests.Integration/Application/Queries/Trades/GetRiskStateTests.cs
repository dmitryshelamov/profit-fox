using Microsoft.Extensions.DependencyInjection;

using ProfitFox.Application.Commands.Trades.OpenTrade;
using ProfitFox.Application.Contracts.Trades;
using ProfitFox.Application.Queries.Trades;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Integration.Application.Commands.Trades;

namespace ProfitFox.Tests.Integration.Application.Queries.Trades;

/// <summary>
///     Change add-to-trade, task 4.5 (design.md, decision 7; spec trade-profit-protection «Пределы считают исходную сумму»):
///     the state of the risk module counts an open trade by its amount at the entry with the sums of its adds, after its sales
///     on the levels too; a trade without adds by its amount as before.
/// </summary>
[NonParallelizable]
public sealed class GetRiskStateTests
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

    // Spec «Сделка с добавкой».
    [Test]
    public async Task A_trade_of_100_USDT_with_an_add_of_50_USDT_that_sold_half_on_a_level_counts_150_USDT()
    {
        Trade trade = await Opened();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Trade.AddOrdered(50m);
            book.Put(new TradeOrder(book.Trade.Id, book.NextNumber, TradeOrderPurpose.Add, null, 0.2m, TradeOrderStatus.Filled, 1, now, "order-add", null, now, Amount: 50m, ClickPrice: 240m));
            book.Fills.Add(new TradeFill("e2", book.Trade.Id, TradeSide.Long, 240m, 0.2m, 0.03m, FillKind.Entry, null, now));
            book.Fills.Add(new TradeFill("e3", book.Trade.Id, TradeSide.Short, 242m, 0.3m, 0.02m, FillKind.Exit, TradeCloseReason.Milestone, now));
            book.Trade.Apply(book.Fills);
            return true;
        }, ["e2", "e3"], CancellationToken.None);

        RiskStateInternal risk = await _bench.Sender.Send(new GetRiskStateQuery());

        Assert.That((await _trades.FindAsync(trade.Id, CancellationToken.None))!.Numbers.Held, Is.EqualTo(0.3m));
        Assert.That((risk.OpenTrades, risk.OpenAmount), Is.EqualTo((1, 150m)));
    }

    // A trade without adds counts as before.
    [Test]
    public async Task A_trade_without_adds_counts_its_amount_at_the_entry()
    {
        await Opened();

        RiskStateInternal risk = await _bench.Sender.Send(new GetRiskStateQuery());

        Assert.That((risk.OpenTrades, risk.OpenAmount), Is.EqualTo((1, 100m)));
    }

    // An open long of 0.4 SOLUSDT for 100 USDT entered at 237.40.
    private async Task<Trade> Opened()
    {
        Idea idea = await _bench.Idea(left: TimeSpan.FromMinutes(30));
        Trade trade = await _bench.Sender.Send(new OpenTradeCommand(idea.Id, null, null));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("e1", book.Trade.Id, TradeSide.Long, 237.40m, 0.4m, 0.05m, FillKind.Entry, null, now));
            book.Trade.Apply(book.Fills);
            book.Put(book.Orders.Single(order => order.Purpose == TradeOrderPurpose.Entry) with { Status = TradeOrderStatus.Filled });
            return true;
        }, ["e1"], CancellationToken.None);
        return trade;
    }
}
