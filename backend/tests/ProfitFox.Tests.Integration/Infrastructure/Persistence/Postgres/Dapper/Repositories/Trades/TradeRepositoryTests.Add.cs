using Dapper;

using Npgsql;

using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.Dapper.Repositories.Trades;

/// <summary>
///     Change add-to-trade, task 2.5: the base of the limit, the sum of the adds and an add to the position read back as they
///     were written, and the counters count a trade with its adds (design.md, decisions 2 and 7, Migration Plan).
/// </summary>
public sealed partial class TradeRepositoryTests
{
    [Test]
    public async Task A_new_trade_reads_back_with_the_price_of_the_click_as_its_base_and_no_adds()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade trade = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now())))!;
        Trade read = (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
        Assert.That((read.LimitBase, read.AddedAmount, read.TotalAmount), Is.EqualTo((237.40m, 0m, 100m)));
    }

    [Test]
    public async Task A_trade_with_an_add_and_the_add_read_back_as_written_and_count_in_the_amount_in_all_trades()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade trade = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now())))!;
        await Apply(trade.Id, Fill(trade, "e-1", TradeSide.Long, 237.40m, FillKind.Entry, null));

        (TradeBook? written, EntryRefusal? refusal) = await _trades.AddAsync(trade.Id, 105m, 1000m, book =>
        {
            book.Trade.AddOrdered(105m);
            book.Put(TradeGenerator.Add(book.Trade, book.NextNumber, 105m, 241m, 0.4m, settled: false));
            return null;
        }, CancellationToken.None);
        await _trades.ChangeAsync(trade.Id, null, book => book.Trade.Added(239.20m, 0.01m, 3m), null, CancellationToken.None);

        TradeBook read = (await _trades.BookAsync(trade.Id, CancellationToken.None))!;
        TradeOrder add = read.Orders.Single(order => order.Purpose == TradeOrderPurpose.Add);
        (int _, decimal amount, bool _) = await _trades.CountersAsync(ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange.Bybit, account.Id, "SOLUSDT", CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That((written, refusal), Is.EqualTo((written, (EntryRefusal?)null)));
            Assert.That((read.Trade.AddedAmount, read.Trade.TotalAmount, read.Trade.LimitBase), Is.EqualTo((105m, 205m, 239.20m)));
            Assert.That((add.Number, add.Amount, add.ClickPrice, add.Quantity, add.Status, add.AddSettled), Is.EqualTo((2, (decimal?)105m, (decimal?)241m, 0.4m, TradeOrderStatus.Pending, false)));
            Assert.That(amount, Is.EqualTo(205m));
        });
    }

    [Test]
    public async Task An_add_beyond_the_amount_in_all_trades_or_under_the_ban_is_refused_and_not_written()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade trade = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now())))!;
        await Apply(trade.Id, Fill(trade, "e-1", TradeSide.Long, 237.40m, FillKind.Entry, null));

        EntryRefusal? Write(TradeBook book)
        {
            book.Trade.AddOrdered(100m);
            book.Put(TradeGenerator.Add(book.Trade, book.NextNumber, 100m, 241m, 0.4m));
            return null;
        }

        (_, EntryRefusal? total) = await _trades.AddAsync(trade.Id, 100m, 150m, Write, CancellationToken.None);
        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync("INSERT INTO trade_halt (id, halted_at, loss, limit_value) VALUES (1, now(), 52.10, 50)");
        }

        (_, EntryRefusal? halt) = await _trades.AddAsync(trade.Id, 100m, 1000m, Write, CancellationToken.None);
        TradeBook read = (await _trades.BookAsync(trade.Id, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That(total!.Check, Is.EqualTo(new EntryCheck("total", false, "В сделках было бы 200 USDT при пределе 150")));
            Assert.That(halt!.Check.Code, Is.EqualTo("halt"));
            Assert.That((read.Trade.AddedAmount, read.Orders.Count), Is.EqualTo((0m, 1)));
        });
    }

    [Test]
    public async Task An_add_to_no_trade_finds_none()
    {
        (TradeBook? book, EntryRefusal? refusal) = await _trades.AddAsync(Guid.NewGuid(), 100m, 1000m, _ => null, CancellationToken.None);
        Assert.That((book, refusal), Is.EqualTo(((TradeBook?)null, (EntryRefusal?)null)));
    }
}
