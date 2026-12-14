using Grpc.Core;

using Tinkoff.InvestApi.V1;

namespace ProfitFox.Tests.Integration.Exchange;

/// <summary>
///     <c>OrdersService</c> of the contract of T-Invest, bound by its names (change take-moex-idea-trades, task 5.1).
/// </summary>
[BindServiceMethod(typeof(FakeOrdersService), nameof(BindService))]
public class FakeOrdersService(FakeTInvest fake)
{
    private const string Service = "tinkoff.public.invest.api.contract.v1.OrdersService";

    public static void BindService(ServiceBinderBase binder, FakeOrdersService? service)
    {
        binder.AddMethod(FakeTInvest.Unary<PostOrderRequest, PostOrderResponse>(Service, "PostOrder"), service is null ? null! : service.PostOrder);
        binder.AddMethod(FakeTInvest.Unary<GetOrderStateRequest, OrderState>(Service, "GetOrderState"), service is null ? null! : service.GetOrderState);
        binder.AddMethod(FakeTInvest.Unary<GetMaxLotsRequest, GetMaxLotsResponse>(Service, "GetMaxLots"), service is null ? null! : service.GetMaxLots);
        binder.AddMethod(FakeTInvest.Unary<GetOrderPriceRequest, GetOrderPriceResponse>(Service, "GetOrderPrice"), service is null ? null! : service.GetOrderPrice);
    }

    public virtual Task<PostOrderResponse> PostOrder(PostOrderRequest request, ServerCallContext context)
    {
        return fake.Handle<PostOrderResponse>("PostOrder", request, context);
    }

    public virtual Task<OrderState> GetOrderState(GetOrderStateRequest request, ServerCallContext context)
    {
        return fake.Handle<OrderState>("GetOrderState", request, context);
    }

    public virtual Task<GetMaxLotsResponse> GetMaxLots(GetMaxLotsRequest request, ServerCallContext context)
    {
        return fake.Handle<GetMaxLotsResponse>("GetMaxLots", request, context);
    }

    public virtual Task<GetOrderPriceResponse> GetOrderPrice(GetOrderPriceRequest request, ServerCallContext context)
    {
        return fake.Handle<GetOrderPriceResponse>("GetOrderPrice", request, context);
    }
}

/// <summary>
///     <c>StopOrdersService</c> of the contract of T-Invest, bound by its names.
/// </summary>
[BindServiceMethod(typeof(FakeStopOrdersService), nameof(BindService))]
public class FakeStopOrdersService(FakeTInvest fake)
{
    private const string Service = "tinkoff.public.invest.api.contract.v1.StopOrdersService";

    public static void BindService(ServiceBinderBase binder, FakeStopOrdersService? service)
    {
        binder.AddMethod(FakeTInvest.Unary<PostStopOrderRequest, PostStopOrderResponse>(Service, "PostStopOrder"), service is null ? null! : service.PostStopOrder);
        binder.AddMethod(FakeTInvest.Unary<GetStopOrdersRequest, GetStopOrdersResponse>(Service, "GetStopOrders"), service is null ? null! : service.GetStopOrders);
        binder.AddMethod(FakeTInvest.Unary<CancelStopOrderRequest, CancelStopOrderResponse>(Service, "CancelStopOrder"), service is null ? null! : service.CancelStopOrder);
    }

    public virtual Task<PostStopOrderResponse> PostStopOrder(PostStopOrderRequest request, ServerCallContext context)
    {
        return fake.Handle<PostStopOrderResponse>("PostStopOrder", request, context);
    }

    public virtual Task<GetStopOrdersResponse> GetStopOrders(GetStopOrdersRequest request, ServerCallContext context)
    {
        return fake.Handle<GetStopOrdersResponse>("GetStopOrders", request, context);
    }

    public virtual Task<CancelStopOrderResponse> CancelStopOrder(CancelStopOrderRequest request, ServerCallContext context)
    {
        return fake.Handle<CancelStopOrderResponse>("CancelStopOrder", request, context);
    }
}

/// <summary>
///     <c>MarketDataService</c> of the contract of T-Invest, bound by its names.
/// </summary>
[BindServiceMethod(typeof(FakeMarketDataService), nameof(BindService))]
public class FakeMarketDataService(FakeTInvest fake)
{
    private const string Service = "tinkoff.public.invest.api.contract.v1.MarketDataService";

    public static void BindService(ServiceBinderBase binder, FakeMarketDataService? service)
    {
        binder.AddMethod(FakeTInvest.Unary<GetLastPricesRequest, GetLastPricesResponse>(Service, "GetLastPrices"), service is null ? null! : service.GetLastPrices);
        binder.AddMethod(FakeTInvest.Unary<GetTradingStatusRequest, GetTradingStatusResponse>(Service, "GetTradingStatus"), service is null ? null! : service.GetTradingStatus);
    }

    public virtual Task<GetLastPricesResponse> GetLastPrices(GetLastPricesRequest request, ServerCallContext context)
    {
        return fake.Handle<GetLastPricesResponse>("GetLastPrices", request, context);
    }

    public virtual Task<GetTradingStatusResponse> GetTradingStatus(GetTradingStatusRequest request, ServerCallContext context)
    {
        return fake.Handle<GetTradingStatusResponse>("GetTradingStatus", request, context);
    }
}

/// <summary>
///     <c>OrdersStreamService</c> of the contract of T-Invest: <c>OrderStateStream</c> of one account.
/// </summary>
[BindServiceMethod(typeof(FakeOrdersStreamService), nameof(BindService))]
public class FakeOrdersStreamService(FakeTInvest fake)
{
    private const string Service = "tinkoff.public.invest.api.contract.v1.OrdersStreamService";

    public static void BindService(ServiceBinderBase binder, FakeOrdersStreamService? service)
    {
        binder.AddMethod(FakeTInvest.Unary<OrderStateStreamRequest, OrderStateStreamResponse>(Service, "OrderStateStream", MethodType.ServerStreaming), service is null ? null! : service.OrderStateStream);
    }

    public virtual Task OrderStateStream(OrderStateStreamRequest request, IServerStreamWriter<OrderStateStreamResponse> responseStream, ServerCallContext context)
    {
        return fake.Serve("OrderStateStream", request, context, FakeTInvest.StreamKind.Orders, request.Accounts.FirstOrDefault(), new HashSet<string>(), fake.OrdersOpening, responseStream);
    }
}

/// <summary>
///     <c>OperationsStreamService</c> of the contract of T-Invest: <c>PositionsStream</c> of one account, with its first
///     snapshot when asked.
/// </summary>
[BindServiceMethod(typeof(FakeOperationsStreamService), nameof(BindService))]
public class FakeOperationsStreamService(FakeTInvest fake)
{
    private const string Service = "tinkoff.public.invest.api.contract.v1.OperationsStreamService";

    public static void BindService(ServiceBinderBase binder, FakeOperationsStreamService? service)
    {
        binder.AddMethod(FakeTInvest.Unary<PositionsStreamRequest, PositionsStreamResponse>(Service, "PositionsStream", MethodType.ServerStreaming), service is null ? null! : service.PositionsStream);
    }

    public virtual Task PositionsStream(PositionsStreamRequest request, IServerStreamWriter<PositionsStreamResponse> responseStream, ServerCallContext context)
    {
        return fake.Serve("PositionsStream", request, context, FakeTInvest.StreamKind.Positions, request.Accounts.FirstOrDefault(), new HashSet<string>(), () => fake.PositionsOpening(request), responseStream);
    }
}

/// <summary>
///     <c>MarketDataStreamService</c> of the contract of T-Invest: <c>MarketDataServerSideStream</c> of the last prices.
/// </summary>
[BindServiceMethod(typeof(FakeMarketDataStreamService), nameof(BindService))]
public class FakeMarketDataStreamService(FakeTInvest fake)
{
    private const string Service = "tinkoff.public.invest.api.contract.v1.MarketDataStreamService";

    public static void BindService(ServiceBinderBase binder, FakeMarketDataStreamService? service)
    {
        binder.AddMethod(FakeTInvest.Unary<MarketDataServerSideStreamRequest, MarketDataResponse>(Service, "MarketDataServerSideStream", MethodType.ServerStreaming), service is null ? null! : service.MarketDataServerSideStream);
    }

    public virtual Task MarketDataServerSideStream(MarketDataServerSideStreamRequest request, IServerStreamWriter<MarketDataResponse> responseStream, ServerCallContext context)
    {
        HashSet<string> uids = [.. request.SubscribeLastPriceRequest?.Instruments.Select(instrument => instrument.InstrumentId) ?? []];
        return fake.Serve("MarketDataServerSideStream", request, context, FakeTInvest.StreamKind.Prices, null, uids, () => fake.PricesOpening(uids), responseStream);
    }
}
