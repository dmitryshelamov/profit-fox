using Dapper;

using Npgsql;

using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.Dapper.Repositories.Trades;

/// <summary>
///     Change take-moex-idea-trades, tasks 2.1–2.3 (design.md, decisions 2, 5, 8 and 9): a trade knows its exchange and the
///     terms of its share, an order its key at the broker and the kinds of the stop orders, a fill whether its fee is an
///     estimate; a charge for the carry is written once; the counters, the day and the ban go by the exchange.
/// </summary>
[NonParallelizable]
public sealed class ShareTradeRepositoryTests
{
    private ITradeRepository _trades = null!;

    [SetUp]
    public async Task Empty()
    {
        await BenchDatabase.Reset();
        _trades = BenchServices.Get<ITradeRepository>();
    }

    // Spec idea-trades «Сделка по акции в рублях».
    [Test]
    public async Task A_trade_on_a_share_is_written_with_its_exchange_roubles_and_lots()
    {
        ExchangeAccount account = await TradeStore.Account("Акции");
        Trade share = TradeGenerator.Share(account.Id, created: Now(), after: TimeSpan.FromMinutes(90));

        Assert.That(await TradeStore.Open(share), Is.Not.Null);
        Trade read = (await _trades.FindAsync(share.Id, CancellationToken.None))!;

        Assert.Multiple(() =>
        {
            Assert.That(read.Exchange, Is.EqualTo(MarketExchange.TInvest));
            Assert.That(read.OnShare, Is.True);
            Assert.That(read.InstrumentUid, Is.EqualTo(share.InstrumentUid));
            Assert.That((read.Lot, read.Quantity, read.Amount), Is.EqualTo((10m, 30m, 9201.00m)));
            Assert.That(read.Currency, Is.EqualTo("RUB"));
            Assert.That(read.FeeRate, Is.EqualTo(0.0005m));
            Assert.That(read.IdeaAfter, Is.EqualTo(TimeSpan.FromMinutes(90)));
            Assert.That(read.AccountName, Is.EqualTo("Акции"));
        });
    }

    // Change edit-share-trade-stop-and-end, task 4.1 (design.md, decision 4): the own duration of a trade on a share in
    // trading time and its end are written by a change and read back; the duration of the idea back is none of its own.
    [Test]
    public async Task The_own_duration_of_a_trade_on_a_share_is_written_and_read_back()
    {
        ExchangeAccount account = await TradeStore.Account("Акции");
        Trade share = (await TradeStore.Open(TradeGenerator.Share(account.Id, created: Now())))!;
        Trade before = (await _trades.FindAsync(share.Id, CancellationToken.None))!;
        DateTimeOffset until = Trade.WholeSecond(Now().AddHours(6));
        await _trades.ChangeAsync(share.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("ti:o1:t1", share.Id, TradeSide.Long, 306.70m, 30m, 4.60m, FillKind.Entry, null, Now()));
            book.Trade.Apply(book.Fills);
            return book.Trade.MoveShareEnd(TimeSpan.FromMinutes(375), TimeSpan.FromMinutes(10), until);
        }, null, CancellationToken.None);

        Trade moved = (await _trades.FindAsync(share.Id, CancellationToken.None))!;
        await _trades.ChangeAsync(share.Id, null, book => book.Trade.MoveShareEnd(TimeSpan.FromHours(4), TimeSpan.FromMinutes(10), until.AddHours(-2)), null, CancellationToken.None);
        Trade back = (await _trades.FindAsync(share.Id, CancellationToken.None))!;

        Assert.Multiple(() =>
        {
            Assert.That(before.TradingAfter, Is.Null);
            Assert.That((moved.TradingAfter, moved.TradingDuration, moved.Until), Is.EqualTo(((TimeSpan?)TimeSpan.FromMinutes(375), (TimeSpan?)TimeSpan.FromMinutes(375), until)));
            Assert.That((back.TradingAfter, back.TradingDuration, back.Until), Is.EqualTo(((TimeSpan?)null, (TimeSpan?)TimeSpan.FromHours(4), until.AddHours(-2))));
            Assert.That(back.IdeaAfter, Is.EqualTo(TimeSpan.FromHours(4)));
        });
    }

    // Review of change edit-share-trade-stop-and-end, round 1: a duration longer than a day — «+1 д» three times — goes
    // through the column interval as it is, not as a time of the day, and is read back as a whole interval of Postgres.
    [Test]
    public async Task An_own_duration_of_a_trade_on_a_share_longer_than_a_day_is_written_and_read_back()
    {
        ExchangeAccount account = await TradeStore.Account("Акции");
        Trade share = (await TradeStore.Open(TradeGenerator.Share(account.Id, created: Now())))!;
        TimeSpan after = TimeSpan.FromHours(30) + TimeSpan.FromMinutes(5);
        await _trades.ChangeAsync(share.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("ti:o1:t1", share.Id, TradeSide.Long, 306.70m, 30m, 4.60m, FillKind.Entry, null, Now()));
            book.Trade.Apply(book.Fills);
            return book.Trade.MoveShareEnd(after, TimeSpan.FromMinutes(10), Trade.WholeSecond(Now().AddDays(4)));
        }, null, CancellationToken.None);

        Trade read = (await _trades.FindAsync(share.Id, CancellationToken.None))!;
        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        double seconds = await connection.ExecuteScalarAsync<double>("SELECT EXTRACT(EPOCH FROM trading_after) FROM trades WHERE id = @Id", new { share.Id });

        Assert.Multiple(() =>
        {
            Assert.That((read.TradingAfter, read.TradingDuration), Is.EqualTo(((TimeSpan?)after, (TimeSpan?)after)));
            Assert.That(seconds, Is.EqualTo(after.TotalSeconds), "30 h 5 min in the column");
        });
    }

    // Spec idea-trades «Прежние сделки»: a row written before the exchange of a trade reads as one of Bybit in USDT.
    [Test]
    public async Task A_trade_written_before_the_exchange_is_of_Bybit_in_usdt()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade old = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now())))!;
        await using (NpgsqlConnection connection = await BenchServices.Get<NpgsqlDataSource>().OpenConnectionAsync())
        {
            // As the migration leaves a row of before: the defaults of the columns.
            await connection.ExecuteAsync(
                "UPDATE trades SET exchange = DEFAULT, instrument_uid = NULL, lot = DEFAULT, currency = DEFAULT, fee_rate = NULL, idea_after_seconds = NULL WHERE id = @Id",
                new { old.Id });
        }

        Trade read = (await _trades.FindAsync(old.Id, CancellationToken.None))!;

        Assert.Multiple(() =>
        {
            Assert.That((read.Exchange, read.Currency, read.Lot), Is.EqualTo((MarketExchange.Bybit, "USDT", 1m)));
            Assert.That((read.InstrumentUid, read.FeeRate, read.IdeaAfter), Is.EqualTo(((string?)null, (decimal?)null, (TimeSpan?)null)));
            Assert.That((read.Quantity, read.Amount, read.Leverage), Is.EqualTo((old.Quantity, old.Amount, old.Leverage)));
        });
    }

    // Task 2.2: the key of the request at the broker reads back the same; the orders of Bybit have none.
    [Test]
    public async Task An_order_keeps_its_request_id_and_the_stop_orders_are_kept_by_their_kind()
    {
        ExchangeAccount account = await TradeStore.Account("Акции");
        Trade share = (await TradeStore.Open(TradeGenerator.Share(account.Id, created: Now())))!;
        Guid stop = Guid.NewGuid(), target = Guid.NewGuid();
        await _trades.ChangeAsync(share.Id, null, book =>
        {
            book.Put(new TradeOrder(share.Id, 2, TradeOrderPurpose.Stop, TradeCloseReason.Stop, 30m, TradeOrderStatus.Pending, 0, share.CreatedAt, null, null, share.CreatedAt, 298.00m, RequestId: stop));
            book.Put(new TradeOrder(share.Id, 3, TradeOrderPurpose.Target, TradeCloseReason.Target, 30m, TradeOrderStatus.Sent, 1, share.CreatedAt, "stop-order-7", null, share.CreatedAt, 318.00m, RequestId: target));
            return true;
        }, null, CancellationToken.None);
        ExchangeAccount bybit = await TradeStore.Account("Основной", 104857322, "key-two");
        Trade sol = (await TradeStore.Open(TradeGenerator.Long(bybit.Id, created: Now())))!;

        IReadOnlyList<TradeBook> holding = await _trades.HoldingAsync(CancellationToken.None);
        TradeOrder[] orders = [.. holding.Single(book => book.Trade.Id == share.Id).Orders];

        Assert.Multiple(() =>
        {
            Assert.That(orders.Select(order => (order.Number, order.Purpose, order.RequestId, order.Price)), Is.EqualTo(new[]
            {
                (1, TradeOrderPurpose.Entry, (Guid?)null, (decimal?)null),
                (2, TradeOrderPurpose.Stop, stop, 298.00m),
                (3, TradeOrderPurpose.Target, target, 318.00m)
            }));
            Assert.That(orders[2].ExchangeOrderId, Is.EqualTo("stop-order-7"));
            Assert.That(holding.Single(book => book.Trade.Id == sol.Id).Orders.Single().RequestId, Is.Null);
        });
    }

    // Task 2.3: a fill of a share is kept with the mark of its estimate; the fee that comes later replaces it in its row.
    [Test]
    public async Task A_fill_keeps_the_mark_of_its_estimated_fee_and_the_fee_of_the_broker_replaces_it()
    {
        ExchangeAccount account = await TradeStore.Account("Акции");
        Trade share = (await TradeStore.Open(TradeGenerator.Share(account.Id, created: Now())))!;
        var fill = new TradeFill("ti:o1:t1", share.Id, TradeSide.Long, 306.70m, 30m, 4.60m, FillKind.Entry, null, Now(), FillFeeState.Estimated);
        await _trades.ChangeAsync(share.Id, null, book =>
        {
            book.Fills.Add(fill);
            book.Trade.Apply(book.Fills);
            return true;
        }, [fill.ExecId], CancellationToken.None);

        TradeFill estimated = (await _trades.FillsAsync(share.Id, CancellationToken.None)).Single();
        TradeBook? changed = await _trades.ChangeAsync(share.Id, null, book =>
        {
            book.Fills[0] = book.Fills[0] with { Fee = 4.21m, FeeState = FillFeeState.Fact };
            book.Trade.Reprice(book.Fills);
            return true;
        }, null, CancellationToken.None);
        TradeFill told = (await _trades.FillsAsync(share.Id, CancellationToken.None)).Single();

        Assert.Multiple(() =>
        {
            Assert.That((estimated.Fee, estimated.FeeState), Is.EqualTo((4.60m, FillFeeState.Estimated)));
            Assert.That((told.Fee, told.FeeState), Is.EqualTo((4.21m, FillFeeState.Fact)));
            Assert.That(changed!.Trade.Numbers.Fees, Is.EqualTo(4.21m));
        });
    }

    // Task 2.3: one operation of the carry is written once, by its id and by the account, the moment and the sum.
    [Test]
    public async Task A_charge_for_the_carry_is_written_once()
    {
        ExchangeAccount account = await TradeStore.Account("Акции");
        DateTimeOffset charged = Now();

        Assert.Multiple(async () =>
        {
            Assert.That(await _trades.CarryOnceAsync("op-1", account.Id, 6.44m, charged, CancellationToken.None), Is.True);
            Assert.That(await _trades.CarryOnceAsync("op-1", account.Id, 6.44m, charged, CancellationToken.None), Is.False, "the same id");
            Assert.That(await _trades.CarryOnceAsync("op-1-renamed", account.Id, 6.44m, charged, CancellationToken.None), Is.False, "the id changed");
            Assert.That(await _trades.CarryOnceAsync("op-2", account.Id, 6.44m, charged.AddDays(1), CancellationToken.None), Is.True, "the next night");
        });
    }

    // Spec trade-risk «Общая сумма по акциям», «Пять сделок Bybit»: the counters of an exchange count its trades only.
    [Test]
    public async Task The_counters_the_day_and_the_trades_held_go_by_the_exchange()
    {
        ExchangeAccount bybit = await TradeStore.Account();
        ExchangeAccount shares = await TradeStore.Account("Акции", 104857322, "key-two");
        await TradeStore.Open(TradeGenerator.Long(bybit.Id, created: Now(), amount: 900m));
        await TradeStore.Open(TradeGenerator.Share(shares.Id, created: Now()));

        Assert.Multiple(async () =>
        {
            Assert.That(await _trades.CountersAsync(MarketExchange.TInvest, null, "", CancellationToken.None), Is.EqualTo((1, 9201.00m, false)));
            Assert.That(await _trades.CountersAsync(MarketExchange.Bybit, null, "", CancellationToken.None), Is.EqualTo((1, 900m, false)));
            Assert.That((await _trades.HoldingAsync(MarketExchange.TInvest, CancellationToken.None)).Select(book => book.Trade.Symbol), Is.EqualTo(new[] { "SBER" }));
            Assert.That((await _trades.HoldingAsync(MarketExchange.Bybit, CancellationToken.None)).Select(book => book.Trade.Symbol), Is.EqualTo(new[] { "SOLUSDT" }));
            Assert.That((await _trades.HoldingAsync(CancellationToken.None)).Count, Is.EqualTo(2));
            Assert.That((await _trades.CountsAsync(MarketExchange.TInvest, CancellationToken.None)).Open, Is.EqualTo(1));
        });
    }

    // Spec trade-risk «Убыток по акциям крипту не закрывает»: the emergency stop of T-Invest closes the trades on the shares
    // only and bans the entries of T-Invest only.
    [Test]
    public async Task The_emergency_stop_of_T_Invest_closes_the_shares_and_leaves_Bybit()
    {
        ExchangeAccount bybit = await TradeStore.Account();
        ExchangeAccount shares = await TradeStore.Account("Акции", 104857322, "key-two");
        Trade sol = (await TradeStore.Open(TradeGenerator.Long(bybit.Id, created: Now())))!;
        Trade sber = (await TradeStore.Open(TradeGenerator.Share(shares.Id, created: Now())))!;
        foreach (Trade trade in new[] { sol, sber })
        {
            await _trades.ChangeAsync(trade.Id, null, book =>
            {
                book.Fills.Add(new TradeFill($"e-{trade.Id:N}", trade.Id, trade.Side, trade.ClickPrice, trade.Quantity, 0m, FillKind.Entry, null, Now()));
                book.Trade.Apply(book.Fills);
                return true;
            }, null, CancellationToken.None);
        }

        ITradeHaltRepository halt = BenchServices.Get<ITradeHaltRepository>();
        Assert.That(await halt.HaltAsync(MarketExchange.TInvest, null!, 5200m, 5000m, Now(), CancellationToken.None), Is.True);

        Assert.Multiple(async () =>
        {
            Assert.That((await halt.GetAsync(MarketExchange.TInvest, CancellationToken.None)).Halted, Is.True);
            Assert.That((await halt.GetAsync(MarketExchange.Bybit, CancellationToken.None)).Halted, Is.False);
            Assert.That((await _trades.FindAsync(sber.Id, CancellationToken.None))!.State, Is.EqualTo(TradeState.Closing));
            Assert.That((await _trades.FindAsync(sol.Id, CancellationToken.None))!.State, Is.EqualTo(TradeState.Open));
            Assert.That(await TradeStore.Open(TradeGenerator.Share(shares.Id, symbol: "GAZP", created: Now())), Is.Null, "the ban of T-Invest");
            Assert.That(await TradeStore.Open(TradeGenerator.Long(bybit.Id, symbol: "XRPUSDT", created: Now())), Is.Not.Null, "Bybit is not banned");
        });
    }

    private static DateTimeOffset Now()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }
}
