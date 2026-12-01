using System.Security.Cryptography.X509Certificates;

using Grpc.Core;
using Grpc.Net.Client;

using Tinkoff.InvestApi.V1;

using StreamOrder = Tinkoff.InvestApi.V1.OrderStateStreamResponse.Types.OrderState;

namespace ProfitFox.Tests.Integration.Exchange;

/// <summary>
///     Change take-moex-idea-trades, task 5.1: the broker of the fake T-Invest — the book of the orders of an account with the
///     idempotency by <c>order_id</c>, the stop orders that go off as market orders, the positions in shares, the three streams,
///     and the switches of the behaviour that is not known — answers the generated clients of the package, the way the contract
///     says: the trades of the stream in shares, the stages of the state in lots.
/// </summary>
[NonParallelizable]
public sealed class FakeTInvestBrokerTests
{
    private const string Account = "2000123456";
    private const string Uid = "uid-sber";

    private FakeTInvest _broker = null!;
    private GrpcChannel _channel = null!;
    private OrdersService.OrdersServiceClient _orders = null!;
    private StopOrdersService.StopOrdersServiceClient _stops = null!;
    private Metadata _headers = null!;

    [SetUp]
    public async Task Start()
    {
        _broker = await FakeTInvest.Start();
        _broker.Share(Uid, "SBER", 10, 300m);
        TestCertificates certificates = TestCertificates.Instance;
        var handler = new SocketsHttpHandler();
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(certificates.Root);
            chain.ChainPolicy.ExtraStore.Add(certificates.Intermediate);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            return chain.Build((X509Certificate2)certificate!);
        };
        _channel = GrpcChannel.ForAddress(_broker.Endpoint, new GrpcChannelOptions { HttpHandler = handler });
        _orders = new OrdersService.OrdersServiceClient(_channel);
        _stops = new StopOrdersService.StopOrdersServiceClient(_channel);
        _headers = new Metadata { { "authorization", "Bearer t.token-value" } };
    }

    [TearDown]
    public async Task Stop()
    {
        _channel.Dispose();
        await _broker.DisposeAsync();
    }

    private static PostOrderRequest Buy(string key, long lots = 3, OrderDirection direction = OrderDirection.Buy, bool confirm = false)
    {
        return new PostOrderRequest { InstrumentId = Uid, Quantity = lots, Direction = direction, AccountId = Account, OrderType = OrderType.Market, OrderId = key, ConfirmMarginTrade = confirm };
    }

    private static PostStopOrderRequest Stop(string key, StopOrderType kind = StopOrderType.StopLoss, long lots = 3)
    {
        return new PostStopOrderRequest
        {
            InstrumentId = Uid,
            Quantity = lots,
            StopPrice = new Quotation { Units = 298 },
            Direction = StopOrderDirection.Sell,
            AccountId = Account,
            StopOrderType = kind,
            ExpirationType = StopOrderExpirationType.GoodTillCancel,
            ExchangeOrderType = ExchangeOrderType.Market,
            OrderId = key
        };
    }

    private OrderState State(string key)
    {
        return _orders.GetOrderState(new GetOrderStateRequest { AccountId = Account, OrderId = key, OrderIdType = OrderIdType.Request }, _headers);
    }

    private static async Task<List<TMessage>> Read<TMessage>(IAsyncStreamReader<TMessage> stream, int count)
    {
        var messages = new List<TMessage>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (messages.Count < count && await stream.MoveNext(timeout.Token))
        {
            messages.Add(stream.Current);
        }

        return messages;
    }

    // Task 5.1: «повтор PostOrder с тем же ключом не создаёт вторую заявку».
    [Test]
    public void A_repeated_PostOrder_with_the_same_key_does_not_create_a_second_order()
    {
        PostOrderResponse first = _orders.PostOrder(Buy("key-1"), _headers);

        RpcException repeated = Assert.Throws<RpcException>(() => _orders.PostOrder(Buy("key-1"), _headers))!;

        Assert.That((repeated.StatusCode, repeated.Status.Detail), Is.EqualTo((StatusCode.InvalidArgument, "30057")));
        Assert.That(_broker.OrdersOf(Account).Select(order => order.OrderId), Is.EqualTo(new[] { first.OrderId }));
        Assert.That(_broker.SecurityOf(Account, Uid), Is.EqualTo((30L, 0L)), "the shares were bought once");
    }

    [Test]
    public void The_broker_that_answers_a_repeated_key_with_the_first_order_gives_it_again_and_still_creates_no_second()
    {
        _broker.RepeatedKey = FakeRepeatedKey.SameOrder;
        PostOrderResponse first = _orders.PostOrder(Buy("key-1"), _headers);

        PostOrderResponse repeated = _orders.PostOrder(Buy("key-1"), _headers);

        Assert.That(repeated.OrderId, Is.EqualTo(first.OrderId));
        Assert.That(_broker.OrdersOf(Account), Has.Count.EqualTo(1));
    }

    // Task 5.1: «стоп-заявка исполняется рыночной заявкой и получает exchange_order_id».
    [Test]
    public void A_stop_order_goes_off_as_a_market_order_of_the_exchange_and_gets_its_number()
    {
        _orders.PostOrder(Buy("entry"), _headers);
        string stopId = _stops.PostStopOrder(Stop("stop-1"), _headers).StopOrderId;

        bool wentOff = _broker.TriggerStop(Account, stopId);

        StopOrder executed = _stops.GetStopOrders(new GetStopOrdersRequest { AccountId = Account, Status = StopOrderStatusOption.StopOrderStatusExecuted }, _headers).StopOrders.Single();
        (string requestId, string orderId, OrderDirection direction, long lots, long lotsExecuted, bool margin) = _broker.OrdersOf(Account).Last();
        Assert.That(wentOff);
        Assert.That(executed.StopOrderId, Is.EqualTo(stopId));
        Assert.That(executed.ExchangeOrderId, Is.EqualTo(orderId).And.Not.Empty);
        Assert.That((direction, lots, lotsExecuted, margin), Is.EqualTo((OrderDirection.Sell, 3L, 3L, false)));
        Assert.That(requestId, Is.Empty, "the exchange order of a stop order carries no key of a request unless the switch says so");
        Assert.That(_broker.SecurityOf(Account, Uid), Is.EqualTo((0L, 0L)));
        Assert.That(_stops.GetStopOrders(new GetStopOrdersRequest { AccountId = Account, Status = StopOrderStatusOption.StopOrderStatusActive }, _headers).StopOrders, Is.Empty);
    }

    [Test]
    public void The_exchange_order_of_a_stop_order_carries_the_key_of_its_request_when_the_switch_says_so()
    {
        _broker.StopOrderCarriesRequestId = true;
        _orders.PostOrder(Buy("entry"), _headers);
        string stopId = _stops.PostStopOrder(Stop("stop-key"), _headers).StopOrderId;

        _broker.TriggerStop(Account, stopId);

        Assert.That(_broker.OrdersOf(Account).Last().RequestId, Is.EqualTo("stop-key"));
    }

    [Test]
    public void A_stop_order_does_not_go_off_outside_the_session_when_the_broker_does_not_activate_it_there()
    {
        _orders.PostOrder(Buy("entry"), _headers);
        string stopId = _stops.PostStopOrder(Stop("stop-1"), _headers).StopOrderId;
        _broker.SessionOpen = false;
        _broker.StopsActivateOutsideSession = false;

        Assert.That(_broker.TriggerStop(Account, stopId), Is.False);

        _broker.StopsActivateOutsideSession = true;
        Assert.That(_broker.TriggerStop(Account, stopId), Is.True, "the other variant of the unknown: it activates");
    }

    [Test]
    public void A_stop_order_does_not_go_off_twice_or_when_it_is_cancelled()
    {
        _orders.PostOrder(Buy("entry"), _headers);
        string stopId = _stops.PostStopOrder(Stop("stop-1"), _headers).StopOrderId;
        string cancelled = _stops.PostStopOrder(Stop("stop-2", StopOrderType.TakeProfit), _headers).StopOrderId;
        _stops.CancelStopOrder(new CancelStopOrderRequest { AccountId = Account, StopOrderId = cancelled }, _headers);

        Assert.That(_broker.TriggerStop(Account, stopId), Is.True);
        Assert.That(_broker.TriggerStop(Account, stopId), Is.False);
        Assert.That(_broker.TriggerStop(Account, cancelled), Is.False);
    }

    // Task 5.1: «сделки потока отданы в штуках, стадии — в лотах».
    [Test]
    public async Task The_trades_of_the_stream_are_in_shares_and_the_stages_of_the_state_in_lots()
    {
        _broker.TradesPerOrder = 2;
        using AsyncServerStreamingCall<OrderStateStreamResponse> stream = new OrdersStreamService.OrdersStreamServiceClient(_channel).OrderStateStream(OrdersRequest(), _headers);
        List<OrderStateStreamResponse> opening = await Read(stream.ResponseStream, 1);
        _orders.PostOrder(Buy("key-1"), _headers);

        List<OrderStateStreamResponse> messages = await Read(stream.ResponseStream, 2);

        StreamOrder done = messages.Last().OrderState;
        OrderState read = State("key-1");
        Assert.That(opening.Single().PayloadCase, Is.EqualTo(OrderStateStreamResponse.PayloadOneofCase.Subscription));
        Assert.That(messages.First().OrderState.ExecutionReportStatus, Is.EqualTo(OrderExecutionReportStatus.ExecutionReportStatusNew), "the stream announces the order first");
        Assert.That((done.LotsExecuted, done.LotSize, done.OrderRequestId), Is.EqualTo((3L, 10, "key-1")));
        Assert.That(done.Trades.Select(trade => trade.Quantity), Is.EqualTo(new[] { 10L, 20L }), "shares: a lot of 10 shares");
        Assert.That(read.Stages.Select(stage => stage.Quantity), Is.EqualTo(new[] { 1L, 2L }), "lots");
        Assert.That(read.LotsExecuted, Is.EqualTo(3));
        Assert.That(done.Trades.Select(trade => trade.TradeId), Is.EqualTo(read.Stages.Select(stage => stage.TradeId)));
    }

    [Test]
    public async Task The_trade_numbers_of_the_stages_differ_from_those_of_the_stream_when_the_switch_says_so()
    {
        _broker.DifferentTradeIds = true;
        using AsyncServerStreamingCall<OrderStateStreamResponse> stream = new OrdersStreamService.OrdersStreamServiceClient(_channel).OrderStateStream(OrdersRequest(), _headers);
        await Read(stream.ResponseStream, 1);
        _orders.PostOrder(Buy("key-1"), _headers);

        StreamOrder done = (await Read(stream.ResponseStream, 2)).Last().OrderState;

        Assert.That(done.Trades.Single().TradeId, Is.Not.EqualTo(State("key-1").Stages.Single().TradeId));
    }

    [Test]
    public void The_positions_are_in_shares_with_the_balance_and_the_blocked_separately()
    {
        _broker.Security(Account, Uid, 0, 30);

        PositionsResponse positions = new OperationsService.OperationsServiceClient(_channel).GetPositions(new PositionsRequest { AccountId = Account }, _headers);

        PositionsSecurities security = positions.Securities.Single();
        Assert.That((security.InstrumentUid, security.Balance, security.Blocked, security.InstrumentType), Is.EqualTo((Uid, 0L, 30L, "share")));
    }

    [Test]
    public void A_sell_without_the_shares_is_refused_with_30034_or_executed_as_the_switch_says_and_with_the_consent_it_is_a_short()
    {
        RpcException refused = Assert.Throws<RpcException>(() => _orders.PostOrder(Buy("sell-1", 2, OrderDirection.Sell), _headers))!;
        _broker.SellWithoutShares = FakeSellWithoutShares.Execute;
        _orders.PostOrder(Buy("sell-2", 1, OrderDirection.Sell), _headers);
        _orders.PostOrder(Buy("sell-3", 1, OrderDirection.Sell, true), _headers);

        Assert.That(refused.Status.Detail, Is.EqualTo("30034"));
        Assert.That(_broker.SecurityOf(Account, Uid), Is.EqualTo((-20L, 0L)));
    }

    [Test]
    public void A_sell_with_the_consent_to_an_uncovered_position_opens_a_short_even_when_the_broker_refuses_it_otherwise()
    {
        _orders.PostOrder(Buy("sell-1", 2, OrderDirection.Sell, true), _headers);

        Assert.That(_broker.SecurityOf(Account, Uid), Is.EqualTo((-20L, 0L)));
    }

    [Test]
    public void The_fee_appears_at_once_after_some_reads_or_by_a_call_as_the_switch_says()
    {
        _broker.FeeAppears = FakeFeeAppears.AfterReads;
        _broker.FeeAfterReads = 2;
        _orders.PostOrder(Buy("key-1", 1), _headers);
        _orders.PostOrder(Buy("key-2", 1), _headers);

        decimal[] afterReads = [.. Enumerable.Range(0, 3).Select(_ => Fee(State("key-1")))];
        _broker.FeeAppears = FakeFeeAppears.ByCall;
        decimal beforeCall = Fee(State("key-2"));
        _broker.ReleaseFees();

        Assert.That(afterReads, Is.EqualTo(new[] { 0m, 1.5m, 1.5m }));
        Assert.That((beforeCall, Fee(State("key-2"))), Is.EqualTo((0m, 1.5m)));
    }

    [Test]
    public void A_new_order_is_not_found_by_the_state_for_as_many_reads_as_the_switch_says_and_a_gone_day_hides_it()
    {
        _broker.OrderStateNotFoundReads = 2;
        _orders.PostOrder(Buy("key-1", 1), _headers);

        StatusCode[] first = [.. Enumerable.Range(0, 2).Select(_ => Assert.Throws<RpcException>(() => State("key-1"))!.StatusCode)];
        Assert.That(State("key-1").OrderRequestId, Is.EqualTo("key-1"));
        _broker.NextDay();
        RpcException yesterday = Assert.Throws<RpcException>(() => State("key-1"))!;
        _broker.YesterdaysOrdersKnown = true;

        Assert.That(first, Is.EqualTo(new[] { StatusCode.NotFound, StatusCode.NotFound }));
        Assert.That(yesterday.Status.Detail, Is.EqualTo("50005"));
        Assert.That(State("key-1").OrderRequestId, Is.EqualTo("key-1"));
    }

    [Test]
    public void The_first_minute_of_the_session_is_refused_with_30098_and_a_refusal_can_be_given_for_the_next_calls_only()
    {
        _broker.FirstMinuteOfSession = true;
        RpcException closed = Assert.Throws<RpcException>(() => _orders.PostOrder(Buy("key-1"), _headers))!;
        _broker.FirstMinuteOfSession = false;
        _broker.RefuseNext("PostOrder", StatusCode.InvalidArgument, "30099", 2);

        RpcException[] outside = [.. Enumerable.Range(0, 2).Select(index => Assert.Throws<RpcException>(() => _orders.PostOrder(Buy($"key-{index}"), _headers))!)];
        PostOrderResponse then = _orders.PostOrder(Buy("key-3"), _headers);

        Assert.That(closed.Status.Detail, Is.EqualTo("30098"));
        Assert.That(outside.Select(refusal => refusal.Status.Detail), Is.EqualTo(new[] { "30099", "30099" }));
        Assert.That(then.ExecutionReportStatus, Is.EqualTo(OrderExecutionReportStatus.ExecutionReportStatusFill));
    }

    [Test]
    public void A_state_with_the_last_stage_missing_for_a_few_reads_is_an_answer_not_counted_yet()
    {
        _broker.TradesPerOrder = 2;
        _broker.StageMismatchReads = 1;
        _orders.PostOrder(Buy("key-1"), _headers);

        OrderState first = State("key-1");
        OrderState second = State("key-1");

        Assert.That((first.Stages.Sum(stage => stage.Quantity), first.LotsExecuted), Is.EqualTo((1L, 3L)));
        Assert.That(second.Stages.Sum(stage => stage.Quantity), Is.EqualTo(3L));
    }

    [Test]
    public async Task A_margin_call_is_an_order_marked_as_the_forced_close_with_its_operation()
    {
        _orders.PostOrder(Buy("entry"), _headers);
        using AsyncServerStreamingCall<OrderStateStreamResponse> stream = new OrdersStreamService.OrdersStreamServiceClient(_channel).OrderStateStream(OrdersRequest(), _headers);
        await Read(stream.ResponseStream, 1);

        _broker.MarginCall(Account, Uid);

        StreamOrder done = (await Read(stream.ResponseStream, 2)).Last().OrderState;
        OperationItem operation = new OperationsService.OperationsServiceClient(_channel).GetOperationsByCursor(new GetOperationsByCursorRequest { AccountId = Account, From = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow.AddHours(-1)), To = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow.AddHours(1)) }, _headers).Items.Last();
        Assert.That((done.Marker, done.Direction, done.LotsExecuted, done.HasOrderRequestId), Is.EqualTo((OrderStateStreamResponse.Types.MarkerType.MarkerMargin, OrderDirection.Sell, 3L, false)));
        Assert.That(operation.Type, Is.EqualTo(OperationType.SellMargin));
        Assert.That(_broker.SecurityOf(Account, Uid), Is.EqualTo((0L, 0L)));
    }

    [Test]
    public void A_charge_for_the_carry_is_an_operation_of_the_margin_fee()
    {
        _broker.CarryFee(Account, Uid, 4.2m, DateTimeOffset.UtcNow);

        OperationItem operation = new OperationsService.OperationsServiceClient(_channel).GetOperationsByCursor(new GetOperationsByCursorRequest { AccountId = Account, From = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow.AddHours(-1)), To = Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow.AddHours(1)) }, _headers).Items.Single();

        Assert.That((operation.Type, operation.Payment.Units, operation.Payment.Nano), Is.EqualTo((OperationType.MarginFee, -4L, -200_000_000)));
    }

    [Test]
    public async Task The_stream_of_the_positions_gives_the_first_snapshot_and_then_the_changes()
    {
        _broker.Security(Account, Uid, 50);
        var request = new PositionsStreamRequest { WithInitialPositions = true, PingSettings = new PingDelaySettings { PingDelayMs = 30_000 } };
        request.Accounts.Add(Account);
        using AsyncServerStreamingCall<PositionsStreamResponse> stream = new OperationsStreamService.OperationsStreamServiceClient(_channel).PositionsStream(request, _headers);

        List<PositionsStreamResponse> opening = await Read(stream.ResponseStream, 2);
        _broker.Hold(Account, Uid, 20, 10);
        PositionsStreamResponse change = (await Read(stream.ResponseStream, 1)).Single();

        Assert.That(opening.Select(message => message.PayloadCase), Is.EqualTo(new[] { PositionsStreamResponse.PayloadOneofCase.Subscriptions, PositionsStreamResponse.PayloadOneofCase.InitialPositions }));
        Assert.That(opening.Last().InitialPositions.Securities.Single().Balance, Is.EqualTo(50));
        Assert.That((change.Position.Securities.Single().Balance, change.Position.Securities.Single().Blocked), Is.EqualTo((20L, 10L)));
    }

    [Test]
    public async Task The_stream_of_the_prices_gives_the_last_price_of_the_shares_asked_for_and_a_break_ends_it()
    {
        var last = new SubscribeLastPriceRequest { SubscriptionAction = SubscriptionAction.Subscribe };
        last.Instruments.Add(new LastPriceInstrument { InstrumentId = Uid });
        using AsyncServerStreamingCall<MarketDataResponse> stream = new MarketDataStreamService.MarketDataStreamServiceClient(_channel).MarketDataServerSideStream(
            new MarketDataServerSideStreamRequest { SubscribeLastPriceRequest = last, PingSettings = new PingDelaySettings { PingDelayMs = 30_000 } }, _headers);
        MarketDataResponse ack = (await Read(stream.ResponseStream, 1)).Single();

        _broker.SetPrice(Uid, 301.25m);
        MarketDataResponse price = (await Read(stream.ResponseStream, 1)).Single();
        _broker.BreakStreams();

        Assert.That(ack.SubscribeLastPriceResponse.LastPriceSubscriptions.Single().SubscriptionStatus, Is.EqualTo(SubscriptionStatus.Success));
        Assert.That((price.LastPrice.InstrumentUid, price.LastPrice.Price.Units, price.LastPrice.Price.Nano), Is.EqualTo((Uid, 301L, 250_000_000)));
        Assert.That(await stream.ResponseStream.MoveNext(CancellationToken.None), Is.False, "a stream that is broken ends");
    }

    [Test]
    public void A_token_the_broker_does_not_take_is_refused_on_every_call()
    {
        _broker.RejectToken("t.token-value");

        RpcException refused = Assert.Throws<RpcException>(() => _orders.PostOrder(Buy("key-1"), _headers))!;

        Assert.That((refused.StatusCode, refused.Status.Detail), Is.EqualTo((StatusCode.Unauthenticated, "40003")));
    }

    [Test]
    public void The_calls_are_limited_with_the_seconds_of_the_reset_and_the_answers_carry_the_headers_of_the_limit()
    {
        _broker.RateLimitHeaders(50, 49);
        using AsyncUnaryCall<PostOrderResponse> call = _orders.PostOrderAsync(Buy("key-1", 1), _headers);
        Metadata answered = call.ResponseHeadersAsync.GetAwaiter().GetResult();
        _broker.RateLimited("PostOrder", 600);

        RpcException limited = Assert.Throws<RpcException>(() => _orders.PostOrder(Buy("key-2"), _headers))!;

        Assert.That((answered.GetValue("x-ratelimit-limit"), answered.GetValue("x-ratelimit-remaining")), Is.EqualTo(("50", "49")));
        Assert.That((limited.StatusCode, limited.Trailers.GetValue("x-ratelimit-reset")), Is.EqualTo((StatusCode.ResourceExhausted, "600")));
    }

    [Test]
    public void The_market_data_and_the_orders_answer_the_status_the_last_price_the_short_limit_and_the_fee_of_a_probe()
    {
        _broker.TradingStatus(Uid, SecurityTradingStatus.DiscreteAuction, true, false);
        _broker.MaxShortLots = 9;
        var market = new MarketDataService.MarketDataServiceClient(_channel);

        GetTradingStatusResponse status = market.GetTradingStatus(new GetTradingStatusRequest { InstrumentId = Uid }, _headers);
        GetMaxLotsResponse maxLots = _orders.GetMaxLots(new GetMaxLotsRequest { AccountId = Account, InstrumentId = Uid }, _headers);
        GetOrderPriceResponse price = _orders.GetOrderPrice(new GetOrderPriceRequest { AccountId = Account, InstrumentId = Uid, Quantity = 34, Direction = OrderDirection.Buy, Price = new Quotation { Units = 300 } }, _headers);

        Assert.That((status.TradingStatus, status.MarketOrderAvailableFlag), Is.EqualTo((SecurityTradingStatus.DiscreteAuction, false)));
        Assert.That(maxLots.SellMarginLimits.SellMaxLots, Is.EqualTo(9));
        Assert.That((price.InitialOrderAmount.Units, price.DealCommission.Units, price.DealCommission.Nano), Is.EqualTo((102_000L, 51L, 0)));
    }

    private static OrderStateStreamRequest OrdersRequest()
    {
        var request = new OrderStateStreamRequest { PingDelayMillis = 30_000 };
        request.Accounts.Add(Account);
        return request;
    }

    private static decimal Fee(OrderState state)
    {
        return state.ExecutedCommission.Units + (state.ExecutedCommission.Nano / 1_000_000_000m);
    }
}
