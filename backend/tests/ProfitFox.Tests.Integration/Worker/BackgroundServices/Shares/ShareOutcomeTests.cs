using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Calendars;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Shares;

/// <summary>
///     Change take-moex-idea-trades, tasks 8.6, 8.7, 9.1 and 9.2 (design.md, decisions 7, 8, 9 and 16): the reason of a close
///     by the stop order or the forced close of the broker, the fills of a past day from the operations of the account, the
///     fee that comes after the fills, the charge for the carry of the shorts, and the loss of the day of T-Invest outside the
///     main session.
/// </summary>
[NonParallelizable]
public sealed class ShareOutcomeTests
{
    // Spec idea-trades «Владелец продал у брокера».
    [Test]
    public async Task Shares_sold_by_hand_close_the_trade_on_the_exchange_and_its_stop_orders_are_cancelled()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open();

        bench.Broker.Trade(ShareTraderBench.BrokerAccount, ShareTraderBench.Uid, TradeSide.Short, 30m, 310.00m);
        await bench.Pass(2);

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.CloseReason), Is.EqualTo((TradeState.Closed, (TradeCloseReason?)TradeCloseReason.Exchange)));
        Assert.That(bench.Broker.Stops(true), Is.Empty);
    }

    // Spec idea-trades «Маржин-колл».
    [Test]
    public async Task A_short_closed_by_the_forced_close_of_the_broker_is_closed_by_its_margin_call()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open(TradeSide.Short);

        bench.Broker.Trade(ShareTraderBench.BrokerAccount, ShareTraderBench.Uid, TradeSide.Long, 30m, 330.00m, "margin");
        await bench.Pass(2);

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.CloseReason), Is.EqualTo((TradeState.Closed, (TradeCloseReason?)TradeCloseReason.MarginCall)));
    }

    // Spec idea-trades «Стенд не работает вечером», «Стоп сработал позавчера», «Идея вечер не видит»: the stop order filled while
    // the bench did not run, the broker no longer knows its exchange order; the operation of the account gives the fill.
    [Test]
    public async Task A_stop_filled_two_days_ago_is_taken_from_the_operations_with_its_reason_and_price()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open();
        bench.Broker.Streams = false;

        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 1, 20, 30));
        bench.Broker.Trigger(bench.Broker.Stops(true).Single(order => order.Kind == BrokerStopKind.StopLoss).StopOrderId, 297.00m, stream: false);
        bench.Broker.ForgetOrders();
        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 3, 11));
        await bench.Pass();
        await bench.After(TimeSpan.FromSeconds(31), 2);

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.Multiple(() =>
        {
            Assert.That((read.State, read.CloseReason, read.Numbers.ExitPrice), Is.EqualTo((TradeState.Closed, (TradeCloseReason?)TradeCloseReason.Stop, (decimal?)297.00m)));
            Assert.That(bench.Broker.Stops(true), Is.Empty, "the target left is cancelled");
        });
    }

    // Task 8.6: one fill told by the stream and by the read with another trade id is not written twice.
    [Test]
    public async Task A_fill_told_by_both_sources_with_another_trade_id_does_not_double_the_quantity()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open();
        TradeFill entry = (await ShareTraderBench.Trades.FillsAsync(trade.Id, CancellationToken.None)).Single();
        Guid request = (await ShareTraderBench.Book(trade.Id)).Orders.Single(order => order.Number == 1).RequestId!.Value;
        string order = entry.ExecId.Split(':')[1];

        bench.Broker.Tell(new ExchangeFill($"ti:{order}:other-id", ShareTraderBench.Uid, request.ToString(), TradeSide.Long, 306.70m, 30m, 0m, ExchangeFillType.Trade, ExchangeStopType.None, bench.Time.GetUtcNow()));
        await bench.Pass();

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.Numbers.Entered), Is.EqualTo((TradeState.Open, 30m)));
    }

    // Spec idea-trades «Прибыльный лонг по акции», «Комиссия пришла позже», «Комиссии ещё нет».
    [Test]
    public async Task The_fees_of_the_broker_replace_their_estimates_even_after_the_close()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open();
        bench.Broker.Trigger(bench.Broker.Stops(true).Single(order => order.Kind == BrokerStopKind.TakeProfit).StopOrderId, 318.00m);
        await bench.Pass(2);
        Trade estimated = await ShareTraderBench.Read(trade.Id);
        TradeFill[] fills = [.. await ShareTraderBench.Trades.FillsAsync(trade.Id, CancellationToken.None)];
        Guid entryRequest = (await ShareTraderBench.Book(trade.Id)).Orders.Single(order => order.Number == 1).RequestId!.Value;

        bench.Broker.TellCommission(entryRequest, 4.60m);
        await bench.Pass();
        string exitOrder = fills.Single(fill => fill.Kind == FillKind.Exit).ExecId.Split(':')[1];
        bench.Broker.Operation(ShareTraderBench.BrokerAccount, new BrokerOperation("op-exit", ShareTraderBench.Uid, BrokerOperationKind.Sell, 318.00m, 30m, 9540m, 4.77m, bench.Time.GetUtcNow(), exitOrder, []));
        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 2, 10, 30));
        await bench.Pass();

        Trade read = await ShareTraderBench.Read(trade.Id);
        TradeFill[] told = [.. await ShareTraderBench.Trades.FillsAsync(trade.Id, CancellationToken.None)];
        Assert.Multiple(() =>
        {
            Assert.That(fills.Select(fill => fill.FeeState), Is.All.EqualTo(FillFeeState.Estimated), "«комиссия уточняется»");
            Assert.That(estimated.Result, Is.EqualTo(339.00m - fills.Sum(fill => fill.Fee)));
            Assert.That(told.Select(fill => (fill.Fee, fill.FeeState)), Is.EquivalentTo(new[] { (4.60m, FillFeeState.Fact), (4.77m, FillFeeState.Fact) }));
            Assert.That((read.State, read.Result), Is.EqualTo((TradeState.Closed, (decimal?)329.63m)));
        });
    }

    // Spec idea-trades «Нулевая комиссия по тарифу»: a zero of the state of an order is no fact; the zero of its operation is.
    [Test]
    public async Task A_zero_fee_is_a_fact_only_by_the_operation_of_the_order()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.CommissionAtOnce = 0m;
        Trade trade = await bench.Open(after: TimeSpan.FromHours(40));
        await bench.After(TimeSpan.FromSeconds(20), 2);
        TradeFill still = (await ShareTraderBench.Trades.FillsAsync(trade.Id, CancellationToken.None)).Single();

        bench.Broker.Operation(ShareTraderBench.BrokerAccount, new BrokerOperation("op-buy", ShareTraderBench.Uid, BrokerOperationKind.Buy, 306.70m, 30m, -9201m, 0m, still.Time, still.ExecId.Split(':')[1], []));
        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 2, 10, 30));
        await bench.Pass();

        TradeFill told = (await ShareTraderBench.Trades.FillsAsync(trade.Id, CancellationToken.None)).Single();
        Assert.That((still.FeeState, told.Fee, told.FeeState), Is.EqualTo((FillFeeState.Estimated, 0m, FillFeeState.Fact)));
    }

    // Spec idea-trades «Брокер комиссию не подтвердил».
    [Test]
    public async Task An_estimate_the_broker_did_not_confirm_in_three_trading_days_is_marked_and_stays()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        Trade trade = await bench.Open(after: TimeSpan.FromHours(40));
        TradeFill estimate = (await ShareTraderBench.Trades.FillsAsync(trade.Id, CancellationToken.None)).Single();

        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 4, 12));
        await bench.Pass();

        TradeFill marked = (await ShareTraderBench.Trades.FillsAsync(trade.Id, CancellationToken.None)).Single();
        Assert.That((marked.Fee, marked.FeeState), Is.EqualTo((estimate.Fee, FillFeeState.Unconfirmed)));
    }

    // Task 9.1: the fee of an order of two trades, counted up by the broker, is laid on its fills by their value.
    [Test]
    public async Task The_fee_of_an_order_of_two_fills_is_laid_by_their_value()
    {
        ShareTraderBench bench = await ShareTraderBench.Start();
        bench.Broker.FillAtOnce = false;
        Trade trade = await bench.Pending();
        await bench.Pass();
        Guid request = bench.Broker.Orders().Single().RequestId;
        bench.Broker.FillOrder(request, 306.00m, 1);
        bench.Broker.FillOrder(request, 307.00m, 2);
        await bench.Pass();

        bench.Broker.TellCommission(request, 4.60m);
        await bench.Pass();

        TradeFill[] fills = [.. (await ShareTraderBench.Trades.FillsAsync(trade.Id, CancellationToken.None)).OrderBy(fill => fill.Price)];
        Assert.That(fills.Select(fill => fill.Fee), Is.EqualTo(new[] { 1.53m, 3.07m }));
        Assert.That(fills.Select(fill => fill.FeeState), Is.All.EqualTo(FillFeeState.Fact));
    }

    // Spec idea-trades «Шорт через ночь», «Шорт внутри дня»; task 9.2: an operation with another id is not written twice.
    [Test]
    public async Task The_charge_for_the_carry_of_a_night_goes_into_the_short_once()
    {
        ShareTraderBench bench = await ShareTraderBench.Start(17);
        Trade trade = await bench.Open(TradeSide.Short);
        await bench.Pass();
        DateTimeOffset charged = MoexDays.Msk(2026, 12, 2, 3);
        bench.Broker.Operation(ShareTraderBench.BrokerAccount, new BrokerOperation("fee-1", null, BrokerOperationKind.CarryFee, 0m, 0m, -28.00m, null, charged, null, []));
        bench.Broker.Operation(ShareTraderBench.BrokerAccount, new BrokerOperation("fee-1-renamed", null, BrokerOperationKind.CarryFee, 0m, 0m, -28.00m, null, charged, null, []));
        decimal before = (await ShareTraderBench.Read(trade.Id)).Numbers.Funding;

        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 2, 10, 1));
        await bench.Pass();

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((before, read.Numbers.Funding), Is.EqualTo((0m, -28.00m)));
    }

    // Spec idea-trades «Два шорта».
    [Test]
    public async Task The_charge_of_a_night_is_shared_among_two_shorts_by_their_value()
    {
        ShareTraderBench bench = await ShareTraderBench.Start(17);
        Trade large = await bench.Open(TradeSide.Short, lots: 3m, symbol: "SBER", price: 1000m);
        Trade small = await bench.Open(TradeSide.Short, lots: 1m, symbol: "GAZP", uid: "gazp-uid", price: 1000m);
        bench.Broker.Operation(ShareTraderBench.BrokerAccount, new BrokerOperation("fee-2", null, BrokerOperationKind.CarryFee, 0m, 0m, -40.00m, null, MoexDays.Msk(2026, 12, 2, 3), null, []));

        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 2, 10, 1));
        await bench.Pass();

        Assert.That(((await ShareTraderBench.Read(large.Id)).Numbers.Funding, (await ShareTraderBench.Read(small.Id)).Numbers.Funding), Is.EqualTo((-30.00m, -10.00m)));
    }

    // Spec trade-risk «Стоп сработал вечером»: the stop order closes a trade at 20:30 past the limit of the day; the ban of
    // T-Invest goes off at once, the other trade closes in the main session and keeps its stop order meanwhile.
    [Test]
    public async Task A_stop_in_the_evening_past_the_limit_of_the_day_halts_T_Invest_and_the_other_trade_waits_for_the_session()
    {
        ShareTraderBench bench = await ShareTraderBench.Start(18, limits: ShareTraderBench.Limits with { MaxDayLoss = 1000m });
        Trade first = await bench.Open();
        Trade second = await bench.Open(symbol: "GAZP", uid: "gazp-uid", price: 120.00m, target: null);

        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 1, 20, 30));
        bench.Broker.Trigger(bench.Broker.Stops(true).First(order => order.Kind == BrokerStopKind.StopLoss && order.Uid == ShareTraderBench.Uid).StopOrderId, 260.00m);
        await bench.Pass(2);

        TradeHalt halt = await BenchServices.Get<ITradeHaltRepository>().GetAsync(MarketExchange.TInvest, CancellationToken.None);
        TradeBook other = await ShareTraderBench.Book(second.Id);
        Assert.Multiple(async () =>
        {
            Assert.That((await ShareTraderBench.Read(first.Id)).CloseReason, Is.EqualTo(TradeCloseReason.Stop));
            Assert.That(halt.Halted, Is.True);
            Assert.That((await BenchServices.Get<ITradeHaltRepository>().GetAsync(MarketExchange.Bybit, CancellationToken.None)).Halted, Is.False);
            Assert.That(other.Trade.State, Is.EqualTo(TradeState.Closing));
            Assert.That(other.Orders.Single(order => order.Purpose == TradeOrderPurpose.Close).NextAttemptAt, Is.EqualTo(MoexDays.Msk(2026, 12, 2, 10)));
            Assert.That(bench.Broker.Stops(true).Single(order => order.Uid == "gazp-uid").Kind, Is.EqualTo(BrokerStopKind.StopLoss));
        });
    }

    // Spec trade-risk «Вечернее движение цены»: outside the session the result stays at the last price of the session.
    [Test]
    public async Task Outside_the_session_the_result_of_an_open_trade_stays_at_the_price_of_the_session()
    {
        ShareTraderBench bench = await ShareTraderBench.Start(18, 50);
        Trade trade = await bench.Open();
        bench.Broker.Tick(ShareTraderBench.Uid, 300.00m);
        await bench.After(TimeSpan.FromSeconds(4));
        decimal? session = (await ShareTraderBench.Read(trade.Id)).Unrealised;

        bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 1, 20));
        bench.Broker.Tick(ShareTraderBench.Uid, 240.00m);
        await bench.After(TimeSpan.FromSeconds(4));

        Assert.That((session, (await ShareTraderBench.Read(trade.Id)).Unrealised), Is.EqualTo(((decimal?)-201.00m, (decimal?)-201.00m)));
    }

    // Spec trade-risk «Выключили при открытой сделке»: off on the server, the open trade is led to its end.
    [Test]
    public async Task With_the_trading_off_an_open_trade_is_still_closed_at_its_end()
    {
        ShareTraderBench bench = await ShareTraderBench.Start(enabled: false);
        Trade trade = await bench.Pending(after: TimeSpan.FromMinutes(20));
        // As if it opened before the switch was turned off.
        bench.Broker.Holdings[(ShareTraderBench.BrokerAccount, ShareTraderBench.Uid)] = 0m;
        await ShareTraderBench.Trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("ti:o-before:t-before", trade.Id, TradeSide.Long, 306.70m, 30m, 4.60m, FillKind.Entry, null, bench.Time.GetUtcNow()));
            book.Trade.Apply(book.Fills);
            book.Put(book.Orders.Single() with { Status = TradeOrderStatus.Filled });
            return true;
        }, null, CancellationToken.None);
        bench.Broker.Holdings[(ShareTraderBench.BrokerAccount, ShareTraderBench.Uid)] = 30m;

        await bench.After(TimeSpan.FromMinutes(11), 2);

        Trade read = await ShareTraderBench.Read(trade.Id);
        Assert.That((read.State, read.CloseReason), Is.EqualTo((TradeState.Closed, (TradeCloseReason?)TradeCloseReason.Time)));
    }
}
