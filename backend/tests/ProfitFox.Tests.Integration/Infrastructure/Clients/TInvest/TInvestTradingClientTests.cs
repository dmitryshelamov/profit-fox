using Grpc.Core;

using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Infrastructure.Clients.TInvest;
using ProfitFox.Tests.Integration.Exchange;

using Tinkoff.InvestApi.V1;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.TInvest;

/// <summary>
///     Change take-moex-idea-trades, task 5.5 (design.md, decisions 1, 4–6, 8, 16 and 18): the positions, the market orders in
///     lots, the state of an order by the key of its request, the stop orders, the short limit, the operations and the probe of
///     the fee, over the fake T-Invest.
/// </summary>
[NonParallelizable]
public sealed class TInvestTradingClientTests
{
    private TInvestRig _rig = null!;

    [SetUp]
    public async Task Start()
    {
        _rig = await TInvestRig.Start();
    }

    [TearDown]
    public async Task Stop()
    {
        await _rig.DisposeAsync();
    }

    private static BrokerOrder Order(TradeSide side, long lots, Guid? request = null, bool confirm = false)
    {
        return new BrokerOrder(TInvestRig.Uid, side, lots, request ?? Guid.NewGuid(), confirm);
    }

    // Spec «Акции заблокированы заявкой».
    [Test]
    public async Task Shares_blocked_by_an_order_are_still_the_position_balance_plus_blocked()
    {
        _rig.Broker.Security(TInvestRig.Account, TInvestRig.Uid, 0, 30);

        IReadOnlyList<ExchangePosition> positions = await _rig.Shares.PositionsAsync(TInvestRig.Credentials, CancellationToken.None);

        Assert.That(positions, Is.EqualTo(new[] { new ExchangePosition(TInvestRig.Uid, TradeSide.Long, 30m, null, null, null, 1m, true, null, null) }));
    }

    [Test]
    public async Task A_position_is_the_free_and_the_blocked_shares_together_and_a_short_is_the_negative_balance()
    {
        _rig.Broker.Share("uid-gazp", "GAZP", 10, 150m).Security(TInvestRig.Account, TInvestRig.Uid, 20, 10).Security(TInvestRig.Account, "uid-gazp", -50);

        IReadOnlyList<ExchangePosition> positions = await _rig.Shares.PositionsAsync(TInvestRig.Credentials, CancellationToken.None);

        Assert.That(positions.Select(position => (position.Symbol, position.Side, position.Size)), Is.EquivalentTo(new[] { (TInvestRig.Uid, (TradeSide?)TradeSide.Long, 30m), ("uid-gazp", TradeSide.Short, 50m) }));
        Assert.That(positions, Has.All.Matches<ExchangePosition>(position => position.OneWay && position.Stop == null && position.Target == null));
    }

    [Test]
    public async Task The_securities_that_are_no_share_and_the_empty_ones_are_not_positions()
    {
        _rig.Broker.Security(TInvestRig.Account, TInvestRig.Uid, 0);
        var answer = new PositionsResponse();
        answer.Securities.Add(new PositionsSecurities { InstrumentUid = "uid-bond", InstrumentType = "bond", Balance = 5 });
        _rig.Broker.Answer("GetPositions", answer);

        Assert.That(await _rig.Shares.PositionsAsync(TInvestRig.Credentials, CancellationToken.None), Is.Empty);
    }

    [Test]
    public async Task A_market_order_goes_in_lots_with_the_key_of_its_request_and_the_consent_as_given()
    {
        var longRequest = Guid.NewGuid();
        var shortRequest = Guid.NewGuid();

        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Order(TradeSide.Long, 3, longRequest), CancellationToken.None);
        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Order(TradeSide.Short, 2, shortRequest, true), CancellationToken.None);

        PostOrderRequest[] sent = [.. _rig.Broker.CallsOf("PostOrder").Select(call => (PostOrderRequest)call.Request)];
        Assert.That(sent.Select(request => (request.InstrumentId, request.Quantity, request.Direction, request.OrderType, request.OrderId, request.ConfirmMarginTrade, request.AccountId)), Is.EqualTo(new[]
        {
            (TInvestRig.Uid, 3L, OrderDirection.Buy, OrderType.Market, longRequest.ToString(), false, TInvestRig.Account),
            (TInvestRig.Uid, 2L, OrderDirection.Sell, OrderType.Market, shortRequest.ToString(), true, TInvestRig.Account)
        }));
        Assert.That(_rig.Broker.SecurityOf(TInvestRig.Account, TInvestRig.Uid).Balance, Is.EqualTo(10), "3 lots bought and 2 sold, a lot of 10 shares");
    }

    [Test]
    public async Task The_state_of_an_order_is_read_by_the_key_of_its_request_with_its_fills_in_shares()
    {
        var request = Guid.NewGuid();
        _rig.Broker.TradesPerOrder = 2;
        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Order(TradeSide.Long, 3, request), CancellationToken.None);

        BrokerOrderState? state = await _rig.Shares.OrderStateAsync(TInvestRig.Credentials, request, TInvestRig.Lot, CancellationToken.None);

        string orderId = _rig.Broker.OrderIdOf(TInvestRig.Account, request.ToString())!;
        Assert.That(state, Is.Not.Null);
        Assert.That(state!.Update, Is.EqualTo(new ExchangeOrderUpdate(TInvestRig.Uid, request.ToString(), orderId, ExchangeOrderState.Filled, 30m, null)));
        Assert.That(state.Fills.Select(fill => (fill.Quantity, fill.Price, fill.Side, fill.OrderLinkId, fill.Type)), Is.EqualTo(new[]
        {
            (10m, 300m, TradeSide.Long, request.ToString(), ExchangeFillType.Trade),
            (20m, 300m, TradeSide.Long, request.ToString(), ExchangeFillType.Trade)
        }), "the stages are in lots, the fills in shares");
        Assert.That(state.Fills.Select(fill => fill.ExecId), Is.All.StartWith($"ti:{orderId}:"));
        var read = (GetOrderStateRequest)_rig.Broker.CallsOf("GetOrderState").Single().Request;
        Assert.That((read.OrderId, read.OrderIdType, read.AccountId), Is.EqualTo((request.ToString(), OrderIdType.Request, TInvestRig.Account)));
    }

    [Test]
    public async Task An_order_the_broker_does_not_know_by_its_request_is_null_and_not_a_failure()
    {
        Assert.That(await _rig.Shares.OrderStateAsync(TInvestRig.Credentials, Guid.NewGuid(), TInvestRig.Lot, CancellationToken.None), Is.Null);
    }

    // Task 5.5: an answer whose stages do not add up to lots_executed is not counted yet; it is read again, not believed.
    [Test]
    public async Task A_state_whose_stages_do_not_add_up_to_the_lots_executed_is_read_again()
    {
        var request = Guid.NewGuid();
        _rig.Broker.TradesPerOrder = 2;
        _rig.Broker.StageMismatchReads = 1;
        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Order(TradeSide.Long, 3, request), CancellationToken.None);

        BrokerOrderState? state = await _rig.Shares.OrderStateAsync(TInvestRig.Credentials, request, TInvestRig.Lot, CancellationToken.None);

        Assert.That(_rig.Broker.CallsOf("GetOrderState"), Has.Count.EqualTo(2));
        Assert.That(state!.Fills.Sum(fill => fill.Quantity), Is.EqualTo(state.Update.Filled).And.EqualTo(30m));
    }

    [Test]
    public async Task A_state_that_never_adds_up_is_read_a_few_times_and_then_given_as_it_is()
    {
        var request = Guid.NewGuid();
        _rig.Broker.TradesPerOrder = 2;
        _rig.Broker.StageMismatchReads = 100;
        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Order(TradeSide.Long, 3, request), CancellationToken.None);

        BrokerOrderState? state = await _rig.Shares.OrderStateAsync(TInvestRig.Credentials, request, TInvestRig.Lot, CancellationToken.None);

        Assert.That(_rig.Broker.CallsOf("GetOrderState"), Has.Count.EqualTo(1 + TInvestShareBroker.StageRereads));
        Assert.That(state!.Update.Filled, Is.EqualTo(30m));
        Assert.That(state.Fills.Sum(fill => fill.Quantity), Is.LessThan(30m));
    }

    [TestCase(FakeFeeAppears.Immediately, 1.5)]
    [TestCase(FakeFeeAppears.AfterReads, 0)]
    [TestCase(FakeFeeAppears.ByCall, 0)]
    public async Task The_fee_of_an_order_is_zero_until_the_broker_tells_it(FakeFeeAppears when, double fee)
    {
        var request = Guid.NewGuid();
        _rig.Broker.FeeAppears = when;
        _rig.Broker.FeeAfterReads = 5;
        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Order(TradeSide.Long, 1, request), CancellationToken.None);

        BrokerOrderState? state = await _rig.Shares.OrderStateAsync(TInvestRig.Credentials, request, TInvestRig.Lot, CancellationToken.None);

        Assert.That(state!.Commission, Is.EqualTo((decimal)fee), "the fee of 0.05 % of 3000 roubles is 1.5");
    }

    [Test]
    public async Task The_fee_of_an_order_appears_in_a_later_read_when_the_broker_tells_it_later()
    {
        var request = Guid.NewGuid();
        _rig.Broker.FeeAppears = FakeFeeAppears.ByCall;
        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Order(TradeSide.Long, 1, request), CancellationToken.None);
        BrokerOrderState? before = await _rig.Shares.OrderStateAsync(TInvestRig.Credentials, request, TInvestRig.Lot, CancellationToken.None);

        _rig.Broker.ReleaseFees();
        BrokerOrderState? after = await _rig.Shares.OrderStateAsync(TInvestRig.Credentials, request, TInvestRig.Lot, CancellationToken.None);

        Assert.That((before!.Commission, after!.Commission), Is.EqualTo((0m, 1.5m)));
    }

    [Test]
    public async Task A_stop_order_is_good_till_cancel_with_a_market_exchange_order_in_lots_and_the_key_of_its_request()
    {
        var request = Guid.NewGuid();

        ExchangeAnswer answer = await _rig.Shares.PostStopOrderAsync(TInvestRig.Credentials, new BrokerStopOrderRequest(TInvestRig.Uid, BrokerStopKind.StopLoss, TradeSide.Short, 3, 298.05m, request, false), CancellationToken.None);

        var sent = (PostStopOrderRequest)_rig.Broker.CallsOf("PostStopOrder").Single().Request;
        Assert.That(answer.Kind, Is.EqualTo(ExchangeAnswerKind.Accepted));
        Assert.That(answer.OrderId, Is.EqualTo(_rig.Broker.StopOrdersOf(TInvestRig.Account).Single().StopOrderId));
        Assert.That((sent.InstrumentId, sent.Quantity, sent.Direction, sent.StopOrderType, sent.ExpirationType, sent.ExchangeOrderType, sent.OrderId, sent.ConfirmMarginTrade), Is.EqualTo((
            TInvestRig.Uid, 3L, StopOrderDirection.Sell, StopOrderType.StopLoss, StopOrderExpirationType.GoodTillCancel, ExchangeOrderType.Market, request.ToString(), false)));
        Assert.That((sent.StopPrice.Units, sent.StopPrice.Nano), Is.EqualTo((298L, 50_000_000)));
    }

    [Test]
    public async Task A_take_profit_goes_as_a_take_profit_and_the_active_stop_orders_are_read_with_their_kind_and_price()
    {
        await _rig.Shares.PostStopOrderAsync(TInvestRig.Credentials, new BrokerStopOrderRequest(TInvestRig.Uid, BrokerStopKind.StopLoss, TradeSide.Short, 3, 298m, Guid.NewGuid(), false), CancellationToken.None);
        await _rig.Shares.PostStopOrderAsync(TInvestRig.Credentials, new BrokerStopOrderRequest(TInvestRig.Uid, BrokerStopKind.TakeProfit, TradeSide.Short, 3, 318m, Guid.NewGuid(), false), CancellationToken.None);

        IReadOnlyList<BrokerStopOrder> active = await _rig.Shares.StopOrdersAsync(TInvestRig.Credentials, false, CancellationToken.None);

        Assert.That(active.Select(stop => (stop.Uid, stop.Kind, stop.Side, stop.Lots, stop.StopPrice, stop.State, stop.ExchangeOrderId)), Is.EqualTo(new[]
        {
            (TInvestRig.Uid, BrokerStopKind.StopLoss, TradeSide.Short, 3L, 298m, BrokerStopState.Active, (string?)null),
            (TInvestRig.Uid, BrokerStopKind.TakeProfit, TradeSide.Short, 3L, 318m, BrokerStopState.Active, null)
        }));
    }

    [Test]
    public void A_stop_order_of_a_kind_the_broker_has_no_place_for_is_refused_before_the_call()
    {
        Assert.ThrowsAsync<ArgumentException>(() => _rig.Shares.PostStopOrderAsync(TInvestRig.Credentials, new BrokerStopOrderRequest(TInvestRig.Uid, BrokerStopKind.Other, TradeSide.Short, 3, 298m, Guid.NewGuid(), false), CancellationToken.None));
        Assert.That(_rig.Broker.Calls, Is.Empty);
    }

    // Fourth round of the review, findings 1 and 3: a repeated stop order is told as 30057 and nothing more — the adapter does
    // not guess by the attributes which stop order the broker took; the loop of the shares decides it by the rows.
    [Test]
    public async Task A_repeated_stop_order_is_told_a_repeat_without_a_guess_of_its_number()
    {
        var order = new BrokerStopOrderRequest(TInvestRig.Uid, BrokerStopKind.StopLoss, TradeSide.Short, 3, 298m, Guid.NewGuid(), false);
        await _rig.Shares.PostStopOrderAsync(TInvestRig.Credentials, order, CancellationToken.None);
        int reads = _rig.Broker.CallsOf("GetStopOrders").Count;

        ExchangeAnswer second = await _rig.Shares.PostStopOrderAsync(TInvestRig.Credentials, order, CancellationToken.None);

        Assert.That((second.Kind, second.Code, second.OrderId), Is.EqualTo((ExchangeAnswerKind.Temporary, ShareBrokerCodes.Duplicate, (string?)null)));
        Assert.That(_rig.Broker.CallsOf("GetStopOrders"), Has.Count.EqualTo(reads), "no read by the attributes");
        Assert.That(_rig.Broker.StopOrdersOf(TInvestRig.Account), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task A_stop_order_is_cancelled_and_then_is_no_longer_active()
    {
        ExchangeAnswer posted = await _rig.Shares.PostStopOrderAsync(TInvestRig.Credentials, new BrokerStopOrderRequest(TInvestRig.Uid, BrokerStopKind.StopLoss, TradeSide.Short, 3, 298m, Guid.NewGuid(), false), CancellationToken.None);

        ExchangeAnswer cancelled = await _rig.Shares.CancelStopOrderAsync(TInvestRig.Credentials, posted.OrderId!, CancellationToken.None);

        Assert.That(cancelled.Kind, Is.EqualTo(ExchangeAnswerKind.Accepted));
        Assert.That(await _rig.Shares.StopOrdersAsync(TInvestRig.Credentials, false, CancellationToken.None), Is.Empty);
    }

    // Design.md, decision 6: «already final» is told by reading the stop orders, not by a code of the refusal.
    [Test]
    public async Task A_stop_order_that_is_no_longer_active_is_unchanged_whatever_the_code_the_broker_refuses_with()
    {
        ExchangeAnswer posted = await _rig.Shares.PostStopOrderAsync(TInvestRig.Credentials, new BrokerStopOrderRequest(TInvestRig.Uid, BrokerStopKind.StopLoss, TradeSide.Short, 3, 298m, Guid.NewGuid(), false), CancellationToken.None);
        await _rig.Shares.CancelStopOrderAsync(TInvestRig.Credentials, posted.OrderId!, CancellationToken.None);

        ExchangeAnswer again = await _rig.Shares.CancelStopOrderAsync(TInvestRig.Credentials, posted.OrderId!, CancellationToken.None);
        ExchangeAnswer unknown = await _rig.Shares.CancelStopOrderAsync(TInvestRig.Credentials, "stop-never-was", CancellationToken.None);

        Assert.That((again.Kind, unknown.Kind), Is.EqualTo((ExchangeAnswerKind.Unchanged, ExchangeAnswerKind.Unchanged)));
    }

    [Test]
    public async Task A_stop_order_that_was_executed_is_unchanged_when_cancelled()
    {
        _rig.Broker.Security(TInvestRig.Account, TInvestRig.Uid, 30);
        ExchangeAnswer posted = await _rig.Shares.PostStopOrderAsync(TInvestRig.Credentials, new BrokerStopOrderRequest(TInvestRig.Uid, BrokerStopKind.StopLoss, TradeSide.Short, 3, 298m, Guid.NewGuid(), false), CancellationToken.None);
        _rig.Broker.TriggerStop(TInvestRig.Account, posted.OrderId!);

        ExchangeAnswer cancelled = await _rig.Shares.CancelStopOrderAsync(TInvestRig.Credentials, posted.OrderId!, CancellationToken.None);

        Assert.That(cancelled.Kind, Is.EqualTo(ExchangeAnswerKind.Unchanged));
    }

    [Test]
    public async Task A_cancel_the_broker_refuses_while_the_stop_order_is_still_active_is_a_refusal_and_an_unanswered_one_is_unknown()
    {
        ExchangeAnswer posted = await _rig.Shares.PostStopOrderAsync(TInvestRig.Credentials, new BrokerStopOrderRequest(TInvestRig.Uid, BrokerStopKind.StopLoss, TradeSide.Short, 3, 298m, Guid.NewGuid(), false), CancellationToken.None);
        _rig.Broker.RefuseNext("CancelStopOrder", StatusCode.InvalidArgument, "30034");
        ExchangeAnswer refused = await _rig.Shares.CancelStopOrderAsync(TInvestRig.Credentials, posted.OrderId!, CancellationToken.None);
        _rig.Broker.RefuseNext("CancelStopOrder", StatusCode.Unavailable, "");
        ExchangeAnswer unknown = await _rig.Shares.CancelStopOrderAsync(TInvestRig.Credentials, posted.OrderId!, CancellationToken.None);

        Assert.That((refused.Kind, refused.Code), Is.EqualTo((ExchangeAnswerKind.Refused, "30034")));
        Assert.That((unknown.Kind, unknown.Code), Is.EqualTo((ExchangeAnswerKind.Temporary, ShareBrokerCodes.Unknown)));
    }

    [Test]
    public async Task The_executed_stop_orders_come_with_the_number_of_the_exchange_order_each_placed()
    {
        _rig.Broker.Security(TInvestRig.Account, TInvestRig.Uid, 30);
        ExchangeAnswer posted = await _rig.Shares.PostStopOrderAsync(TInvestRig.Credentials, new BrokerStopOrderRequest(TInvestRig.Uid, BrokerStopKind.TakeProfit, TradeSide.Short, 3, 318m, Guid.NewGuid(), false), CancellationToken.None);
        Assert.That(_rig.Broker.TriggerStop(TInvestRig.Account, posted.OrderId!));

        IReadOnlyList<BrokerStopOrder> executed = await _rig.Shares.StopOrdersAsync(TInvestRig.Credentials, true, CancellationToken.None);

        Assert.That(executed.Single().State, Is.EqualTo(BrokerStopState.Executed));
        Assert.That(executed.Single().ExchangeOrderId, Is.EqualTo(_rig.Broker.OrdersOf(TInvestRig.Account).Single().OrderId));
        Assert.That(await _rig.Shares.StopOrdersAsync(TInvestRig.Credentials, false, CancellationToken.None), Is.Empty);
    }

    [Test]
    public async Task The_short_limit_is_the_lots_the_broker_would_sell_on_the_margin_credit()
    {
        _rig.Broker.MaxShortLots = 17;

        long lots = await _rig.Shares.MaxShortLotsAsync(TInvestRig.Credentials, TInvestRig.Uid, 300m, CancellationToken.None);

        var sent = (GetMaxLotsRequest)_rig.Broker.CallsOf("GetMaxLots").Single().Request;
        Assert.That(lots, Is.EqualTo(17));
        Assert.That((sent.InstrumentId, sent.AccountId, TInvestUnits.Of(sent.Price)), Is.EqualTo((TInvestRig.Uid, TInvestRig.Account, 300m)));
    }

    [Test]
    public async Task The_operations_come_by_the_cursor_page_after_page_with_their_kind_fee_and_trades()
    {
        for (int index = 0; index < 3; index++)
        {
            await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Order(TradeSide.Long, 1), CancellationToken.None);
        }

        _rig.Broker.MarginCall(TInvestRig.Account, TInvestRig.Uid);
        _rig.Broker.CarryFee(TInvestRig.Account, TInvestRig.Uid, 4.2m, DateTimeOffset.UtcNow);
        _rig.Broker.OperationsPageSize = 2;

        IReadOnlyList<BrokerOperation> operations = await _rig.Shares.OperationsAsync(TInvestRig.Credentials, TInvestRig.Uid, DateTimeOffset.UtcNow.AddHours(-1), CancellationToken.None);

        Assert.That(_rig.Broker.CallsOf("GetOperationsByCursor"), Has.Count.EqualTo(3), "five operations in pages of two");
        Assert.That(operations.Select(operation => operation.Kind), Is.EqualTo(new[] { BrokerOperationKind.Buy, BrokerOperationKind.Buy, BrokerOperationKind.Buy, BrokerOperationKind.MarginCallSell, BrokerOperationKind.CarryFee }));
        BrokerOperation buy = operations[0];
        Assert.That((buy.Uid, buy.Price, buy.Quantity, buy.Fee), Is.EqualTo((TInvestRig.Uid, 300m, 10m, (decimal?)1.5m)));
        Assert.That(buy.TradeIds, Has.Count.EqualTo(1));
        Assert.That(operations[3].Quantity, Is.EqualTo(30m));
        Assert.That(operations[4], Has.Property(nameof(BrokerOperation.Fee)).Null);
        Assert.That(operations[4].Payment, Is.EqualTo(-4.2m));
    }

    [Test]
    public async Task The_operations_of_one_share_or_of_all_and_a_zero_fee_that_is_a_fact()
    {
        _rig.Broker.Share("uid-gazp", "GAZP", 10, 150m).FeeRate = 0m;
        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Order(TradeSide.Long, 1), CancellationToken.None);
        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, new BrokerOrder("uid-gazp", TradeSide.Long, 1, Guid.NewGuid(), false), CancellationToken.None);
        DateTimeOffset from = DateTimeOffset.UtcNow.AddHours(-1);

        IReadOnlyList<BrokerOperation> one = await _rig.Shares.OperationsAsync(TInvestRig.Credentials, "uid-gazp", from, CancellationToken.None);
        IReadOnlyList<BrokerOperation> all = await _rig.Shares.OperationsAsync(TInvestRig.Credentials, null, from, CancellationToken.None);

        Assert.That(one.Select(operation => operation.Uid), Is.EqualTo(new[] { "uid-gazp" }));
        Assert.That(all, Has.Count.EqualTo(2));
        Assert.That(one.Single().Fee, Is.EqualTo(0m));
    }

    // Design.md, decision 18.
    [Test]
    public async Task The_probe_of_the_fee_buys_at_least_100_000_roubles_and_the_rate_is_the_deal_commission_over_the_amount()
    {
        _rig.Broker.FeeRate = 0.0004m;

        decimal? rate = await _rig.Shares.FeeRateAsync(TInvestRig.Credentials, TInvestRig.Uid, 300m, TInvestRig.Lot, CancellationToken.None);

        var sent = (GetOrderPriceRequest)_rig.Broker.CallsOf("GetOrderPrice").Single().Request;
        Assert.That(rate, Is.EqualTo(0.0004m));
        Assert.That(sent.Quantity * TInvestRig.Lot * 300m, Is.GreaterThanOrEqualTo(100_000m).And.LessThan(100_000m + 3000m), "the least whole number of lots over 100 000 roubles");
        Assert.That((sent.Direction, sent.InstrumentId, sent.AccountId), Is.EqualTo((OrderDirection.Buy, TInvestRig.Uid, TInvestRig.Account)));
        Assert.That(_rig.Broker.CallsOf("PostOrder"), Is.Empty, "the probe places nothing");
    }

    [Test]
    public async Task The_probe_of_a_dear_share_takes_one_lot_at_least()
    {
        _rig.Broker.Share("uid-dear", "DEAR", 1, 250_000m);

        decimal? rate = await _rig.Shares.FeeRateAsync(TInvestRig.Credentials, "uid-dear", 250_000m, 1, CancellationToken.None);

        Assert.That(((GetOrderPriceRequest)_rig.Broker.CallsOf("GetOrderPrice").Single().Request).Quantity, Is.EqualTo(1));
        Assert.That(rate, Is.EqualTo(0.0005m));
    }

    [Test]
    public void The_probe_needs_a_price_and_a_lot()
    {
        Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _rig.Shares.FeeRateAsync(TInvestRig.Credentials, TInvestRig.Uid, 0m, 10m, CancellationToken.None));
        Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _rig.Shares.FeeRateAsync(TInvestRig.Credentials, TInvestRig.Uid, 300m, 0m, CancellationToken.None));
    }

    [Test]
    public void The_credentials_without_an_account_of_the_broker_are_refused_before_any_call()
    {
        Assert.ThrowsAsync<ArgumentException>(() => _rig.Shares.PositionsAsync(new ExchangeCredentials("", TInvestRig.Token), CancellationToken.None));
        Assert.That(_rig.Broker.Calls, Is.Empty);
    }

    [Test]
    public async Task An_account_the_token_does_not_see_is_a_refusal_with_the_number_of_the_broker()
    {
        ExchangeException refused = Assert.ThrowsAsync<ExchangeException>(() => _rig.Shares.PositionsAsync(ExchangeCredentials.TInvest(TInvestRig.Token, "2000999999"), CancellationToken.None))!;

        Assert.That(refused.Message, Is.EqualTo("Т-Инвест отказал в GetPositions: брокер отказал, код 50002"));
        await Task.CompletedTask;
    }

    [Test]
    public async Task The_state_of_a_gone_day_is_not_found_unless_the_broker_knows_it()
    {
        var request = Guid.NewGuid();
        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Order(TradeSide.Long, 1, request), CancellationToken.None);
        _rig.Broker.NextDay();

        BrokerOrderState? forgotten = await _rig.Shares.OrderStateAsync(TInvestRig.Credentials, request, TInvestRig.Lot, CancellationToken.None);
        _rig.Broker.YesterdaysOrdersKnown = true;
        BrokerOrderState? known = await _rig.Shares.OrderStateAsync(TInvestRig.Credentials, request, TInvestRig.Lot, CancellationToken.None);

        Assert.That((forgotten, known?.Update.State), Is.EqualTo(((BrokerOrderState?)null, (ExchangeOrderState?)ExchangeOrderState.Filled)));
    }

    [Test]
    public async Task A_new_order_the_stream_knows_is_not_found_by_its_request_for_as_many_reads_as_the_broker_lags()
    {
        var request = Guid.NewGuid();
        _rig.Broker.OrderStateNotFoundReads = 2;
        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Order(TradeSide.Long, 1, request), CancellationToken.None);

        BrokerOrderState?[] reads =
        [
            await _rig.Shares.OrderStateAsync(TInvestRig.Credentials, request, TInvestRig.Lot, CancellationToken.None),
            await _rig.Shares.OrderStateAsync(TInvestRig.Credentials, request, TInvestRig.Lot, CancellationToken.None),
            await _rig.Shares.OrderStateAsync(TInvestRig.Credentials, request, TInvestRig.Lot, CancellationToken.None)
        ];

        Assert.That(reads.Select(read => read is null), Is.EqualTo(new[] { true, true, false }));
    }

    [Test]
    public async Task The_clock_of_the_test_is_the_clock_of_the_adapter()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 7, 0, 0, TimeSpan.Zero));
        await using TInvestRig timed = await TInvestRig.Start(time);
        timed.Broker.Security(TInvestRig.Account, TInvestRig.Uid, 0);

        await timed.Shares.OperationsAsync(TInvestRig.Credentials, null, time.GetUtcNow().AddHours(-1), CancellationToken.None);

        Assert.That(((GetOperationsByCursorRequest)timed.Broker.CallsOf("GetOperationsByCursor").Single().Request).To.ToDateTimeOffset(), Is.EqualTo(time.GetUtcNow()));
    }
}
