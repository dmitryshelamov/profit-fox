using Dapper;

using Npgsql;

using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Ideas.Enums;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Lists;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Ideas;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.Dapper.Repositories.Trades;

/// <summary>
///     Change take-idea-trades, task 4.2 (design.md, decisions 1, 7 and 12): the entry under the advisory lock with the limits
///     counted anew, a fill kept once by its id, the lists with pages and sorting, and the trades of a removed account.
/// </summary>
[NonParallelizable]
public sealed partial class TradeRepositoryTests
{
    private ITradeRepository _trades = null!;

    [SetUp]
    public async Task Empty()
    {
        await BenchDatabase.Reset();
        _trades = BenchServices.Get<ITradeRepository>();
    }

    [Test]
    public async Task Of_two_entries_at_once_with_a_limit_of_one_trade_one_passes()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade sol = TradeGenerator.Long(account.Id, symbol: "SOLUSDT", created: Now());
        Trade xrp = TradeGenerator.Long(account.Id, symbol: "XRPUSDT", created: Now());

        EntryRefusal?[] answers = await Task.WhenAll(
            _trades.OpenAsync(sol, TradeGenerator.Order(sol, 1, TradeOrderPurpose.Entry), 1, 1000m, CancellationToken.None),
            _trades.OpenAsync(xrp, TradeGenerator.Order(xrp, 1, TradeOrderPurpose.Entry), 1, 1000m, CancellationToken.None));

        Assert.That(answers.Count(answer => answer is null), Is.EqualTo(1));
        Assert.That(answers.Single(answer => answer is not null)!.Check, Is.EqualTo(new EntryCheck("open", false, "Открыто 1 сделок из 1")));
        Assert.That((await _trades.CountsAsync(CancellationToken.None)).Open, Is.EqualTo(1));
    }

    [Test]
    public async Task An_entry_beyond_the_amount_in_all_a_taken_pair_and_the_ban_are_refused()
    {
        ExchangeAccount account = await TradeStore.Account();
        Assert.That(await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now())), Is.Not.Null);

        Trade other = TradeGenerator.Long(account.Id, symbol: "XRPUSDT", created: Now());
        Assert.That((await _trades.OpenAsync(other, TradeGenerator.Order(other, 1, TradeOrderPurpose.Entry), 5, 150m, CancellationToken.None))!.Check.Code, Is.EqualTo("total"));
        Trade same = TradeGenerator.Long(account.Id, created: Now());
        Assert.That((await _trades.OpenAsync(same, TradeGenerator.Order(same, 1, TradeOrderPurpose.Entry), 5, 1000m, CancellationToken.None))!.Check.Code, Is.EqualTo("pairTrade"));

        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync("INSERT INTO trade_halt (id, halted_at, loss, limit_value) VALUES (1, now(), 52.10, 50)");
        }

        Assert.That((await _trades.OpenAsync(other, TradeGenerator.Order(other, 1, TradeOrderPurpose.Entry), 5, 1000m, CancellationToken.None))!.Check.Code, Is.EqualTo("halt"));
    }

    [Test]
    public async Task A_written_trade_reads_back_whole_with_its_entry_order()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade trade = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now())))!;

        IReadOnlyList<TradeBook> holding = await _trades.HoldingAsync(CancellationToken.None);

        Trade read = holding.Single().Trade;
        Assert.Multiple(() =>
        {
            Assert.That(read.Id, Is.EqualTo(trade.Id));
            Assert.That((read.Symbol, read.Side, read.Amount, read.Leverage, read.Quantity, read.Stop, read.Target), Is.EqualTo((trade.Symbol, trade.Side, trade.Amount, trade.Leverage, trade.Quantity, trade.Stop, trade.Target)));
            Assert.That((read.Until, read.CreatedAt, read.EntryWait, read.StopAttempts, read.Timeframe), Is.EqualTo((trade.Until, trade.CreatedAt, trade.EntryWait, trade.StopAttempts, trade.Timeframe)));
            Assert.That(read.State, Is.EqualTo(TradeState.Pending));
            Assert.That(holding.Single().Orders.Single().LinkId, Is.EqualTo(TradeOrderId.Format(trade.Id, 1)));
        });
    }

    // A fill told twice — by the stream and by a read of REST — is kept once, and the outcome does not change.
    [Test]
    public async Task A_fill_told_again_is_kept_once_and_changes_nothing()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade trade = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now())))!;
        TradeFill entry = Fill(trade, "e-1", TradeSide.Long, 237.40m, FillKind.Entry, null);
        TradeFill exit = Fill(trade, "x-1", TradeSide.Short, 245.54m, FillKind.Exit, TradeCloseReason.Target);

        await Apply(trade.Id, entry, exit);
        decimal? result = (await _trades.FindAsync(trade.Id, CancellationToken.None))!.Result;
        TradeBook again = (await Apply(trade.Id, entry, exit))!;

        Assert.That(again.Known, Is.EquivalentTo(new[] { "e-1", "x-1" }));
        Assert.That((await _trades.FillsAsync(trade.Id, CancellationToken.None)).Count, Is.EqualTo(2));
        Trade closed = (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
        Assert.That((closed.State, closed.CloseReason, closed.Result), Is.EqualTo((TradeState.Closed, (TradeCloseReason?)TradeCloseReason.Target, result)));
        Assert.That(result, Is.EqualTo(3.256m));
    }

    // Change apply-loss-limit-to-open-trades, task 3.2 (design.md, decisions 1 and 2): the stop of the idea and the limit
    // written at the entry read back; a stop counted anew is written with its source, its limit and its mark to be sent.
    [Test]
    public async Task The_stop_of_the_idea_and_the_limit_read_back_and_a_stop_counted_anew_is_written()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade written = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now(), clickPrice: 100m, stop: 90m, stopSource: StopSource.Limit, ideaStop: 85.004m, lossLimit: 10m)))!;
        Trade read = (await _trades.FindAsync(written.Id, CancellationToken.None))!;
        Assert.That((read.IdeaStop, read.LossLimit, read.StopMoved), Is.EqualTo(((decimal?)85.004m, (decimal?)10m, false)));

        await Apply(written.Id, Fill(written, "e-1", TradeSide.Long, 100m, FillKind.Entry, null));
        await _trades.ChangeAsync(written.Id, null, book => book.Trade.Recount(3m, 0.01m), null, CancellationToken.None);

        Trade counted = (await _trades.FindAsync(written.Id, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That((counted.State, counted.Stop, counted.StopSource), Is.EqualTo((TradeState.Open, 97m, StopSource.Limit)));
            Assert.That((counted.IdeaStop, counted.LossLimit, counted.StopMoved), Is.EqualTo(((decimal?)85.004m, (decimal?)3m, true)));
        });

        await _trades.ChangeAsync(written.Id, null, book =>
        {
            book.Trade.StopMoved = false;
            return book.Trade.Recount(10m, 0.01m);
        }, null, CancellationToken.None);
        Trade back = (await _trades.FindAsync(written.Id, CancellationToken.None))!;
        Assert.That((back.Stop, back.StopSource, back.LossLimit, back.StopMoved), Is.EqualTo((90m, StopSource.Limit, (decimal?)10m, true)));
    }

    // Change edit-trade-stop-and-plan, task 2.4 (design.md, decisions 2, 5, 6 and 8), as change hand-stop-over-loss-limit,
    // task 2.5, rewrote it: the stop the owner set by hand — the stop of the idea at the click stays —, the refusal of the
    // exchange, the new plan, a trailing to clear and the mark of an order of a level to cancel read back.
    [Test]
    public async Task The_stop_set_by_hand_the_refusal_the_new_plan_and_the_mark_to_cancel_read_back()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade written = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now(), ideaStop: 231.38m, lossLimit: 3m,
            plan: new ProfitPlan { BreakevenTrigger = 1m, Levels = [new ProfitLevel(2m, 50m)], TrailingTrigger = 3m, TrailingDistance = 1m })))!;
        await Apply(written.Id, Fill(written, "e-1", TradeSide.Long, 237.42m, FillKind.Entry, null));
        await _trades.ChangeAsync(written.Id, null, book =>
        {
            book.Put(TradeGenerator.Milestone(book.Trade, book.NextNumber, 1, 242.17m, 0.2m) with { CancelRequested = true });
            book.Trade.Trailing = TrailingState.Placed;
            book.Trade.SetHandStop(228.00m, 0.01m);
            book.Trade.StopRefusal = "Bybit: нет";
            book.Trade.ChangePlan([new ProfitLevel(3m, 30m)], null, null);
            return true;
        }, null, CancellationToken.None);

        TradeBook read = (await _trades.ChangeAsync(written.Id, null, _ => false, null, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That((read.Trade.IdeaStop, read.Trade.Stop, read.Trade.StopSource, read.Trade.StopMoved, read.Trade.LossLimit), Is.EqualTo(((decimal?)231.38m, 228.00m, StopSource.Hand, true, (decimal?)3m)));
            Assert.That(read.Trade.StopRefusal, Is.EqualTo("Bybit: нет"));
            Assert.That(read.Trade.Plan, Is.EqualTo(new ProfitPlan { BreakevenTrigger = 1m, Levels = [new ProfitLevel(3m, 30m)] }));
            Assert.That(read.Trade.Trailing, Is.EqualTo(TrailingState.Clearing));
            Assert.That(read.Orders.Single(order => order.Purpose == TradeOrderPurpose.Milestone).CancelRequested, Is.True);
        });
    }

    // Spec idea-trades «Только закрытые сделки».
    [Test]
    public async Task The_closed_trades_of_a_removed_account_keep_its_name()
    {
        ExchangeAccount old = await TradeStore.Account("Старый");
        Trade trade = (await TradeStore.Open(TradeGenerator.Long(old.Id, accountName: "Старый", created: Now())))!;
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Trade.Cancel("вход не ушёл вовремя", Now());
            return true;
        }, null, CancellationToken.None);
        Assert.That(await _trades.HoldsAnyAsync(old.Id, CancellationToken.None), Is.False);

        await BenchServices.Get<IExchangeAccountRepository>().DeleteAsync(old.Id, CancellationToken.None);

        ListPage<TradeListItem> closed = await _trades.ListAsync(new TradeListQuery(false, new ListOrder("exitTime", true, 1, 50)), CancellationToken.None);
        Assert.That(closed.Items.Select(item => (item.Trade.AccountId, item.Trade.AccountName)), Is.EqualTo(new[] { ((Guid?)null, "Старый") }));
    }

    [Test]
    public async Task A_holding_trade_of_the_account_is_told()
    {
        ExchangeAccount account = await TradeStore.Account();
        await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now()));
        Assert.That(await _trades.HoldsAnyAsync(account.Id, CancellationToken.None), Is.True);
    }

    [Test]
    public async Task The_lists_go_by_pages_sorted_with_the_outcome_of_the_idea()
    {
        ExchangeAccount account = await TradeStore.Account();
        foreach (string symbol in new[] { "AUSDT", "BUSDT", "CUSDT" })
        {
            await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: symbol, created: Now()));
        }

        ListPage<TradeListItem> first = await _trades.ListAsync(new TradeListQuery(true, new ListOrder("symbol", false, 1, 2)), CancellationToken.None);
        ListPage<TradeListItem> second = await _trades.ListAsync(new TradeListQuery(true, new ListOrder("symbol", false, 2, 2)), CancellationToken.None);

        Assert.That((first.Total, first.Items.Select(item => item.Trade.Symbol)), Is.EqualTo((3, new[] { "AUSDT", "BUSDT" })));
        Assert.That(second.Items.Select(item => item.Trade.Symbol), Is.EqualTo(new[] { "CUSDT" }));
        Assert.That((await _trades.ListAsync(new TradeListQuery(false, new ListOrder("exitTime", true, 1, 50)), CancellationToken.None)).Total, Is.Zero);
        foreach (string field in ProfitFox.Domain.Services.Lists.ListFields.Trades.Select(field => field.Name))
        {
            Assert.DoesNotThrowAsync(() => _trades.ListAsync(new TradeListQuery(false, new ListOrder(field, true, 1, 50)), CancellationToken.None), field);
        }
    }

    [Test]
    public async Task The_trade_of_an_idea_is_its_latest_not_cancelled()
    {
        ExchangeAccount account = await TradeStore.Account();
        var idea = Guid.NewGuid();
        Trade cancelled = (await TradeStore.Open(TradeGenerator.Long(account.Id, idea: idea, created: Now())))!;
        await _trades.ChangeAsync(cancelled.Id, null, book =>
        {
            book.Trade.Cancel("нет", Now());
            return true;
        }, null, CancellationToken.None);
        Assert.That(await _trades.ByIdeasAsync([idea], CancellationToken.None), Is.Empty);

        Trade open = (await TradeStore.Open(TradeGenerator.Long(account.Id, idea: idea, created: Now())))!;

        Assert.That((await _trades.ByIdeasAsync([idea], CancellationToken.None))[idea], Is.EqualTo((open.Id, TradeState.Pending)));
    }

    [Test]
    public async Task The_day_takes_the_outcomes_closed_from_its_start_and_the_results_of_the_holding_trades()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade trade = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now())))!;
        await Apply(trade.Id, Fill(trade, "e-1", TradeSide.Long, 100m, FillKind.Entry, null));
        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync("UPDATE trades SET unrealised = -12 WHERE id = @Id", new { trade.Id });
        }

        (IReadOnlyList<(DateTimeOffset ClosedAt, decimal Result)> closed, IReadOnlyList<decimal> open) = await _trades.DayAsync(Now().AddHours(-1), CancellationToken.None);

        Assert.That((closed.Count, open), Is.EqualTo((0, new[] { -12m })));
    }

    [Test]
    public async Task The_counts_sum_the_outcomes_and_the_fees_of_the_closed_trades_only()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade won = (await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: "SOLUSDT", created: Now())))!;
        Trade lost = (await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: "XRPUSDT", created: Now())))!;
        Trade holding = (await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: "ADAUSDT", created: Now())))!;
        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync(
                "UPDATE trades SET state = 'closed', closed_at = now(), result = @Result, fees = @Fees WHERE id = @Id",
                new[] { new { won.Id, Result = 5.5m, Fees = 0.4m }, new { lost.Id, Result = -2.25m, Fees = 0.35m } });
            await connection.ExecuteAsync("UPDATE trades SET fees = 0.1, unrealised = -3 WHERE id = @Id", new { holding.Id });
        }

        (int open, int closed, decimal result, decimal fees, _) = await _trades.CountsAsync(CancellationToken.None);

        Assert.That((open, closed, result, fees), Is.EqualTo((1, 2, 3.25m, 0.75m)));
    }

    [Test]
    public async Task The_counts_sum_the_unrealised_results_of_the_open_trades_only()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade up = (await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: "SOLUSDT", created: Now())))!;
        Trade down = (await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: "XRPUSDT", created: Now())))!;
        Trade unmarked = (await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: "ADAUSDT", created: Now())))!;
        Trade closed = (await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: "DOGEUSDT", created: Now())))!;
        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync(
                "UPDATE trades SET unrealised = @Unrealised WHERE id = @Id",
                new[] { new { up.Id, Unrealised = (decimal?)4.5m }, new { down.Id, Unrealised = (decimal?)-1.25m }, new { unmarked.Id, Unrealised = (decimal?)null } });
            await connection.ExecuteAsync(
                "UPDATE trades SET state = 'closed', closed_at = now(), result = 1, fees = 0.1, unrealised = 7 WHERE id = @Id",
                new { closed.Id });
        }

        (int open, _, _, _, decimal unrealised) = await _trades.CountsAsync(CancellationToken.None);

        Assert.That((open, unrealised), Is.EqualTo((3, 3.25m)));
    }

    private Task<TradeBook?> Apply(Guid id, params TradeFill[] fills)
    {
        return _trades.ChangeAsync(id, null, book =>
        {
            foreach (TradeFill fill in fills.Where(fill => !book.Known.Contains(fill.ExecId)))
            {
                book.Fills.Add(fill);
            }

            book.Trade.Apply(book.Fills);
            return true;
        }, [.. fills.Select(fill => fill.ExecId)], CancellationToken.None);
    }

    // Change add-profit-protection, task 4.3: a trade with its plan, its breakeven, its trailing and the orders of its levels
    // reads back the same.
    [Test]
    public async Task A_trade_with_a_plan_a_breakeven_a_trailing_and_orders_of_levels_reads_back_the_same()
    {
        ExchangeAccount account = await TradeStore.Account();
        var plan = new ProfitPlan { BreakevenTrigger = 0.3m, Levels = [new ProfitLevel(1m, 50m), new ProfitLevel(2m, 25m)], TrailingTrigger = 1m, TrailingDistance = 0.5m };
        Trade trade = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now(), plan: plan)))!;
        DateTimeOffset moved = Now();

        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Trade.BreakevenStop = 237.67m;
            book.Trade.BreakevenAt = moved;
            book.Trade.Trailing = TrailingState.Refused;
            book.Trade.TrailingRefusal = "Bybit: TrailingStop:118700000 set for Buy position should be lower than base_price";
            book.Put(TradeGenerator.Milestone(book.Trade, 2, 1, 239.77m, 0.2m) with { ExchangeOrderId = "order-2" });
            book.Put(TradeGenerator.Milestone(book.Trade, 3, 2, 242.15m, 0m, TradeOrderStatus.Rejected, "меньше минимума пары 0.1"));
            return true;
        }, null, CancellationToken.None);

        TradeBook read = (await _trades.HoldingAsync(CancellationToken.None)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(read.Trade.Plan, Is.EqualTo(plan));
            Assert.That((read.Trade.BreakevenStop, read.Trade.BreakevenAt, read.Trade.ActiveStop), Is.EqualTo(((decimal?)237.67m, (DateTimeOffset?)moved, 237.67m)));
            Assert.That((read.Trade.Trailing, read.Trade.TrailingRefusal), Is.EqualTo((TrailingState.Refused, "Bybit: TrailingStop:118700000 set for Buy position should be lower than base_price")));
            // The moments the store writes are checked by their own tests (change add-trade-events, task 2.2).
            Assert.That(read.Orders.Skip(1).Select(order => order with { SentAt = null, EndedAt = null }), Is.EqualTo(new[]
            {
                TradeGenerator.Milestone(trade, 2, 1, 239.77m, 0.2m) with { ExchangeOrderId = "order-2" },
                TradeGenerator.Milestone(trade, 3, 2, 242.15m, 0m, TradeOrderStatus.Rejected, "меньше минимума пары 0.1")
            }));
            Assert.That((read.Orders[0].Price, read.Orders[0].Level), Is.EqualTo(((decimal?)null, (int?)null)));
        });

        Assert.That((await _trades.FindAsync(trade.Id, CancellationToken.None))!.Plan, Is.EqualTo(plan));
        TradeListItem item = (await _trades.ListAsync(new TradeListQuery(true, new ListOrder("symbol", false, 1, 50)), CancellationToken.None)).Items.Single();
        Assert.That(item.Milestones.Select(order => (order.Level, order.Status)), Is.EqualTo(new[] { ((int?)1, TradeOrderStatus.Sent), ((int?)2, TradeOrderStatus.Rejected) }));
    }

    // A trade written before the migration has none of the new columns: no plan, no breakeven, no trailing, no levels.
    [Test]
    public async Task A_trade_written_before_the_migration_reads_without_a_plan()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade trade = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now())))!;
        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync("UPDATE trades SET breakeven_trigger = NULL, profit_levels = NULL, trailing_trigger = NULL, trailing_distance = NULL, breakeven_stop = NULL, breakeven_at = NULL, trailing_state = NULL, trailing_refusal = NULL");
        }

        Trade read = (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
        Assert.That((read.Plan, read.BreakevenStop, read.BreakevenAt, read.Trailing, read.ActiveStop), Is.EqualTo((ProfitPlan.None, (decimal?)null, (DateTimeOffset?)null, TrailingState.None, trade.Stop)));
        TradeListItem item = (await _trades.ListAsync(new TradeListQuery(true, new ListOrder("symbol", false, 1, 50)), CancellationToken.None)).Items.Single();
        Assert.That(item.Milestones, Is.Empty);
    }

    // Design.md, decision 7: a trade that no longer holds its pair and still has orders of levels sent or not sent yet.
    [Test]
    public async Task The_trades_closed_with_orders_of_levels_left_are_found_and_others_are_not()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade left = (await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: "SOLUSDT", created: Now())))!;
        Trade done = (await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: "XRPUSDT", created: Now())))!;
        Trade open = (await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: "LTCUSDT", created: Now())))!;
        foreach (Trade trade in new[] { left, done, open })
        {
            await _trades.ChangeAsync(trade.Id, null, book =>
            {
                book.Put(TradeGenerator.Milestone(book.Trade, 2, 1, 239.77m, 0.2m, trade == done ? TradeOrderStatus.Cancelled : TradeOrderStatus.Sent));
                if (trade != open)
                {
                    book.Trade.Cancel("test", Now());
                }

                return true;
            }, null, CancellationToken.None);
        }

        IReadOnlyList<TradeBook> unsettled = await _trades.UnsettledAsync(CancellationToken.None);
        Assert.That(unsettled.Select(book => book.Trade.Id), Is.EqualTo(new[] { left.Id }));
        Assert.That(unsettled.Single().Orders.Select(order => order.Number), Is.EqualTo(new[] { 2 }));
    }

    // Review of the main session, finding 8: a trade in «Ошибка» is no longer led, and its orders of levels are found too.
    [Test]
    public async Task A_trade_in_error_with_orders_of_levels_left_is_found()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade failed = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now())))!;
        await _trades.ChangeAsync(failed.Id, null, book =>
        {
            book.Put(TradeGenerator.Milestone(book.Trade, 2, 1, 239.77m, 0.2m));
            book.Trade.Fail("позиция на бирже больше сделки");
            return true;
        }, null, CancellationToken.None);

        Assert.That((await _trades.UnsettledAsync(CancellationToken.None)).Select(book => book.Trade.Id), Is.EqualTo(new[] { failed.Id }));
    }

    // Change add-trade-window, task 2.2 (design.md, decision 2): a moved end is kept, the end of the idea stays.
    [Test]
    public async Task A_trade_with_a_moved_end_reads_with_the_new_end_and_the_end_of_its_idea()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade trade = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now())))!;
        DateTimeOffset idea = trade.Until!.Value;
        DateTimeOffset moved = idea.AddHours(2);
        moved = moved.AddTicks(-(moved.Ticks % TimeSpan.TicksPerSecond));

        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Trade.Apply([Fill(book.Trade, "e1", TradeSide.Long, 237.40m, FillKind.Entry, null)]);
            return book.Trade.MoveEnd(moved, Now());
        }, null, CancellationToken.None);

        Trade found = (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
        Trade holding = (await _trades.HoldingAsync(CancellationToken.None)).Single().Trade;
        Trade listed = (await _trades.ListAsync(new TradeListQuery(true, new ListOrder("symbol", false, 1, 50)), CancellationToken.None)).Items.Single().Trade;
        Assert.Multiple(() =>
        {
            foreach (Trade read in new[] { found, holding, listed })
            {
                Assert.That((read.State, read.Until, read.IdeaUntil), Is.EqualTo((TradeState.Open, moved, idea)));
            }
        });
    }

    // «До срока» sorts by the end of the trade, not of its idea.
    [Test]
    public async Task The_list_sorted_by_the_time_left_goes_by_the_end_of_the_trade()
    {
        ExchangeAccount account = await TradeStore.Account();
        DateTimeOffset now = Now();
        Trade first = (await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: "AUSDT", created: now, until: now.AddHours(1))))!;
        await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: "BUSDT", created: now, until: now.AddHours(2)));
        await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: "CUSDT", created: now, until: now.AddHours(3)));
        await _trades.ChangeAsync(first.Id, null, book =>
        {
            book.Trade.Apply([Fill(book.Trade, "e1", TradeSide.Long, 237.40m, FillKind.Entry, null)]);
            return book.Trade.MoveEnd(now.AddHours(4), now);
        }, null, CancellationToken.None);

        ListPage<TradeListItem> page = await _trades.ListAsync(new TradeListQuery(true, new ListOrder("left", false, 1, 50)), CancellationToken.None);

        Assert.That(page.Items.Select(item => item.Trade.Symbol), Is.EqualTo(new[] { "BUSDT", "CUSDT", "AUSDT" }));
    }

    // Change add-trade-window, task 3.3 (design.md, decision 5): one trade reads as its row of the list — the outcome of its
    // closed idea and the orders of its levels; a trade that is not there is none.
    [Test]
    public async Task One_trade_reads_as_its_row_of_the_list()
    {
        ExchangeAccount account = await TradeStore.Account();
        Idea idea = IdeaGenerator.Generate(symbol: "SOLUSDT", moment: Now().AddHours(-1));
        IIdeaRepository ideas = BenchServices.Get<IIdeaRepository>();
        await ideas.AddAsync(idea, CancellationToken.None);
        idea.State = IdeaState.Closed;
        idea.Result = 0.0213;
        await ideas.SaveAsync(idea, CancellationToken.None);
        Trade trade = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now(), idea: idea.Id)))!;
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Put(TradeGenerator.Milestone(book.Trade, 2, 1, 239.77m, 0.2m));
            book.Put(TradeGenerator.Milestone(book.Trade, 3, 2, 242.15m, 0m, TradeOrderStatus.Rejected, "меньше минимума пары 0.1"));
            return true;
        }, null, CancellationToken.None);

        TradeListItem? item = await _trades.ItemAsync(trade.Id, CancellationToken.None);
        TradeListItem row = (await _trades.ListAsync(new TradeListQuery(true, new ListOrder("symbol", false, 1, 50)), CancellationToken.None)).Items.Single();

        Assert.That(item, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That((item!.Trade.Id, item.IdeaResult), Is.EqualTo((trade.Id, row.IdeaResult)));
            Assert.That(item.IdeaResult, Is.EqualTo(0.0213).Within(1e-9));
            Assert.That(item.Milestones, Is.EqualTo(row.Milestones));
            Assert.That(item.Milestones.Select(order => order.Level), Is.EqualTo(new int?[] { 1, 2 }));
        });
        Assert.That(await _trades.ItemAsync(Guid.NewGuid(), CancellationToken.None), Is.Null);
    }

    // Change add-trade-events, task 2.2 (design.md, decision 1): the store writes when the exchange took an order and when
    // it ended in the same write that changes its state, and never writes a moment over.
    [Test]
    public async Task An_order_gets_its_moments_when_its_state_changes_and_keeps_the_first_ones()
    {
        DateTimeOffset start = await DatabaseNow();
        ExchangeAccount account = await TradeStore.Account();
        Trade trade = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now())))!;
        TradeOrder written = (await Book(trade.Id)).Orders.Single();
        Assert.That((written.SentAt, written.EndedAt), Is.EqualTo(((DateTimeOffset?)null, (DateTimeOffset?)null)), "an order written and not sent has no moments");

        await Put(trade.Id, order => order with { Status = TradeOrderStatus.Sent, ExchangeOrderId = "b-1" });
        TradeOrder sent = (await Book(trade.Id)).Orders.Single();
        await Put(trade.Id, order => order with { Status = TradeOrderStatus.Filled });
        TradeOrder filled = (await Book(trade.Id)).Orders.Single();
        await Put(trade.Id, order => order with { Attempts = order.Attempts + 1 });
        TradeOrder again = (await Book(trade.Id)).Orders.Single();

        Assert.Multiple(() =>
        {
            Assert.That(sent.SentAt, Is.Not.Null.And.GreaterThanOrEqualTo(start));
            Assert.That(sent.EndedAt, Is.Null);
            Assert.That(filled.SentAt, Is.EqualTo(sent.SentAt), "the moment of the take is not written over");
            Assert.That(filled.EndedAt, Is.Not.Null.And.GreaterThanOrEqualTo(sent.SentAt!.Value));
            Assert.That((again.SentAt, again.EndedAt), Is.EqualTo((filled.SentAt, filled.EndedAt)), "the same state written again changes no moment");
        });
    }

    // Change add-trade-events, task 2.2: an order of a level written at once as refused ends at its write and was never taken.
    [Test]
    public async Task An_order_written_at_once_as_refused_ends_at_its_write()
    {
        DateTimeOffset start = await DatabaseNow();
        ExchangeAccount account = await TradeStore.Account();
        Trade trade = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now())))!;

        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Put(TradeGenerator.Milestone(book.Trade, 2, 1, 241.10m, 0.2m, TradeOrderStatus.Rejected, "доля больше остатка"));
            return true;
        }, null, CancellationToken.None);

        TradeOrder refused = (await Book(trade.Id)).Orders.Single(order => order.Number == 2);
        Assert.That(refused.SentAt, Is.Null);
        Assert.That(refused.EndedAt, Is.Not.Null.And.GreaterThanOrEqualTo(start));
    }

    // Change add-trade-events, task 4.1 (design.md, decision 3): a trade reads with its orders by their numbers and its own
    // fills; a trade that is not there is none.
    [Test]
    public async Task A_book_reads_the_trade_with_its_orders_by_number_and_only_its_fills()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade trade = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now())))!;
        Trade other = (await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: "XRPUSDT", created: Now())))!;
        await _trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Put(TradeGenerator.Milestone(book.Trade, 3, 2, 242.15m, 0.2m));
            book.Put(TradeGenerator.Milestone(book.Trade, 2, 1, 239.77m, 0.2m));
            return true;
        }, null, CancellationToken.None);
        await Apply(trade.Id, Fill(trade, "e-1", TradeSide.Long, 237.40m, FillKind.Entry, null));
        await Apply(other.Id, Fill(other, "o-1", TradeSide.Long, 0.52m, FillKind.Entry, null));

        TradeBook? book = await _trades.BookAsync(trade.Id, CancellationToken.None);

        Assert.That(book, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(book!.Trade.Id, Is.EqualTo(trade.Id));
            Assert.That(book.Orders.Select(order => order.Number), Is.EqualTo(new[] { 1, 2, 3 }));
            Assert.That(book.Fills.Select(fill => fill.ExecId), Is.EqualTo(new[] { "e-1" }));
        });
        Assert.That(await _trades.BookAsync(Guid.NewGuid(), CancellationToken.None), Is.Null);
    }

    // Change add-trade-events, task 4.1: the read of the feed takes no lock — a change that holds the trade does not hold it.
    [Test]
    public async Task A_book_is_read_while_a_change_holds_the_trade()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade trade = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now())))!;
        using var holding = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Task<TradeBook?> change = Task.Run(() => _trades.ChangeAsync(trade.Id, null, _ =>
        {
            holding.Set();
            release.Wait(TimeSpan.FromSeconds(30));
            return false;
        }, null, CancellationToken.None));
        Assert.That(holding.Wait(TimeSpan.FromSeconds(30)), Is.True, "the change holds the trade");

        Task<TradeBook?> read;
        bool done;
        try
        {
            read = _trades.BookAsync(trade.Id, CancellationToken.None);
            done = await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(5))) == read;
        }
        finally
        {
            release.Set();
            await change;
        }

        Assert.That(done, Is.True, "the read does not wait for the lock of the change");
        Assert.That((await read)!.Trade.Id, Is.EqualTo(trade.Id));
    }

    private async Task<TradeBook> Book(Guid id)
    {
        return (await _trades.ChangeAsync(id, null, _ => false, null, CancellationToken.None))!;
    }

    private async Task Put(Guid id, Func<TradeOrder, TradeOrder> change)
    {
        await _trades.ChangeAsync(id, null, book =>
        {
            book.Put(change(book.Orders.Single()));
            return true;
        }, null, CancellationToken.None);
    }

    // Change add-manual-trades, task 3.1 (design.md, decision 1): a trade by hand without an end is written and reads back as
    // it was, alone and in the list.
    [Test]
    public async Task A_trade_by_hand_without_an_end_reads_back_as_it_was()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade trade = (await TradeStore.Open(TradeGenerator.Manual(account.Id, typedStop: 233.00m, stop: 233.00m, stopSource: StopSource.Idea, target: 248.00m, created: Now())))!;

        Trade read = (await _trades.FindAsync(trade.Id, CancellationToken.None))!;
        Trade listed = (await _trades.ListAsync(new TradeListQuery(true, new ListOrder("symbol", false, 1, 50)), CancellationToken.None)).Items.Single().Trade;
        Assert.Multiple(() =>
        {
            foreach (Trade back in new[] { read, listed })
            {
                Assert.That(back.Manual, Is.True);
                Assert.That((back.IdeaId, back.StrategyId, back.Strategy, back.Version), Is.EqualTo(((Guid?)null, (Guid?)null, (string?)null, (int?)null)));
                Assert.That((back.Timeframe, back.IdeaMoment, back.IdeaUntil, back.IdeaEntry, back.Until), Is.EqualTo(((TimeSpan?)null, (DateTimeOffset?)null, (DateTimeOffset?)null, (decimal?)null, (DateTimeOffset?)null)));
                Assert.That((back.Stop, back.StopSource, back.IdeaStop, back.LossLimit, back.Target), Is.EqualTo((233.00m, StopSource.Idea, (decimal?)233.00m, (decimal?)3m, (decimal?)248.00m)));
                Assert.That((back.ClickPrice, back.Amount, back.Quantity, back.AccountId, back.CreatedAt), Is.EqualTo((trade.ClickPrice, trade.Amount, trade.Quantity, trade.AccountId, trade.CreatedAt)));
            }
        });
    }

    [Test]
    public async Task The_database_refuses_some_fields_of_an_idea_a_trade_by_hand_off_Bybit_and_an_idea_without_an_end()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade idea = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: Now())))!;
        Trade manual = (await TradeStore.Open(TradeGenerator.Manual(account.Id, symbol: "XRPUSDT", created: Now())))!;

        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        Assert.Multiple(() =>
        {
            Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("UPDATE trades SET strategy_name = NULL WHERE id = @Id", new { idea.Id }));
            Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("UPDATE trades SET timeframe = '1h' WHERE id = @Id", new { manual.Id }));
            Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("UPDATE trades SET exchange = 'tinvest' WHERE id = @Id", new { manual.Id }));
            Assert.ThrowsAsync<PostgresException>(() => connection.ExecuteAsync("UPDATE trades SET until = NULL WHERE id = @Id", new { idea.Id }));
        });
    }

    // Task 3.2 (design.md, decision 5): the trades without an end go after those with one, whichever way; the empty strategy too.
    [Test]
    public async Task The_trades_by_hand_go_last_by_the_time_left_and_by_the_strategy_both_ways()
    {
        ExchangeAccount account = await TradeStore.Account();
        DateTimeOffset now = Now();
        await TradeStore.Open(TradeGenerator.Manual(account.Id, symbol: "AUSDT", created: now));
        await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: "BUSDT", created: now, until: now.AddHours(1)));
        await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: "CUSDT", created: now, until: now.AddHours(2)));

        Assert.Multiple(async () =>
        {
            foreach ((string sort, bool descending, string[] symbols) in new[]
                     {
                         ("left", false, new[] { "BUSDT", "CUSDT", "AUSDT" }),
                         ("left", true, new[] { "CUSDT", "BUSDT", "AUSDT" })
                     })
            {
                ListPage<TradeListItem> page = await _trades.ListAsync(new TradeListQuery(true, new ListOrder(sort, descending, 1, 50)), CancellationToken.None);
                Assert.That(page.Items.Select(item => item.Trade.Symbol), Is.EqualTo(symbols), $"{sort} {descending}");
            }

            // The two trades by an idea share their strategy: only the place of the trade by hand is told.
            foreach (bool descending in new[] { false, true })
            {
                ListPage<TradeListItem> page = await _trades.ListAsync(new TradeListQuery(true, new ListOrder("strategy", descending, 1, 50)), CancellationToken.None);
                Assert.That(page.Items.Last().Trade.Symbol, Is.EqualTo("AUSDT"), $"strategy {descending}");
            }
        });
    }

    [Test]
    public async Task The_list_of_a_pair_has_only_its_trades()
    {
        ExchangeAccount account = await TradeStore.Account();
        await TradeStore.Open(TradeGenerator.Manual(account.Id, symbol: "SOLUSDT", created: Now()));
        await TradeStore.Open(TradeGenerator.Long(account.Id, symbol: "XRPUSDT", created: Now()));

        ListPage<TradeListItem> page = await _trades.ListAsync(new TradeListQuery(true, new ListOrder("symbol", false, 1, 50), "SOLUSDT"), CancellationToken.None);

        Assert.That((page.Total, page.Items.Single().Trade.Symbol, page.Items.Single().Trade.Manual), Is.EqualTo((1, "SOLUSDT", true)));
    }

    // Task 3.3: a trade by hand counts in the limits and in the day as any trade.
    [Test]
    public async Task A_trade_by_hand_counts_in_the_limits_and_in_the_day()
    {
        ExchangeAccount account = await TradeStore.Account();
        Trade trade = (await TradeStore.Open(TradeGenerator.Manual(account.Id, created: Now())))!;
        await Apply(trade.Id, Fill(trade, "e-1", TradeSide.Long, 238.42m, FillKind.Entry, null));
        await Apply(trade.Id, Fill(trade, "x-1", TradeSide.Short, 227.92m, FillKind.Exit, TradeCloseReason.Stop));

        Trade other = TradeGenerator.Manual(account.Id, symbol: "XRPUSDT", created: Now());
        (int open, decimal amount, bool taken) = await _trades.CountersAsync(ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange.Bybit, account.Id, "XRPUSDT", CancellationToken.None);
        (IReadOnlyList<(DateTimeOffset ClosedAt, decimal Result)> closed, _) = await _trades.DayAsync(Now().AddHours(-1), CancellationToken.None);
        Assert.Multiple(async () =>
        {
            Assert.That((open, amount, taken), Is.EqualTo((0, 0m, false)));
            Assert.That(closed.Single().Result, Is.EqualTo(-4.20m));
            Assert.That(await _trades.OpenAsync(other, TradeGenerator.Order(other, 1, TradeOrderPurpose.Entry), 5, 1000m, CancellationToken.None), Is.Null);
            Assert.That((await _trades.CountersAsync(ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange.Bybit, account.Id, "XRPUSDT", CancellationToken.None)).Item3, Is.True);
        });
    }

    // The clock of the database: the moments of an order are its now().
    private static async Task<DateTimeOffset> DatabaseNow()
    {
        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        return new DateTimeOffset(await connection.ExecuteScalarAsync<DateTime>("SELECT now()"));
    }

    private static TradeFill Fill(Trade trade, string id, TradeSide side, decimal price, FillKind kind, TradeCloseReason? reason)
    {
        return new TradeFill(id, trade.Id, side, price, 0.4m, 0m, kind, reason, Now().AddSeconds(kind == FillKind.Entry ? 1 : 2));
    }

    private static DateTimeOffset Now()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }
}
