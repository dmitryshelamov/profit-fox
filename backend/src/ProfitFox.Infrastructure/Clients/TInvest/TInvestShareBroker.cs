using Google.Protobuf.WellKnownTypes;

using Grpc.Core;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

using Tinkoff.InvestApi.V1;

namespace ProfitFox.Infrastructure.Clients.TInvest;

/// <summary>
///     The broker T-Invest for the trades on the shares (change take-moex-idea-trades, design.md, decisions 1, 4–8, 14–16 and
///     18): the market data, the status of the trading kept 5 seconds per share, the positions, the market orders in lots, the
///     stop orders, the operations and the probe of the fee, every call through <see cref="TInvestCall" />. An answer to a write
///     is told by the table of decision 14: an outcome not known is Temporary with <see cref="ShareBrokerCodes.Unknown" />,
///     never a refusal.
/// </summary>
internal sealed class TInvestShareBroker(TInvestClients clients, TInvestCall call, TInvestTrading trading, TimeProvider time) : IShareBroker
{
    /// <summary>
    ///     The value a probe of the fee buys at least (design.md, decision 18): the fee is counted in kopecks, and on a small sum
    ///     the rounding distorts the rate.
    /// </summary>
    public const decimal ProbeValue = 100_000m;

    /// <summary>
    ///     How many times the state of an order is read again when the sum of its stages is not <c>lots_executed</c> — the
    ///     answer is not counted yet (design.md, decision 1) —, and how long it waits between the reads.
    /// </summary>
    public const int StageRereads = 2;

    public static readonly TimeSpan StageRereadDelay = TimeSpan.FromMilliseconds(200);

    // The pages of the operations one read goes through at most.
    private const int OperationPages = 50;

    // How far back the executed stop orders are asked for: the executed ones are read when the position is found empty, which
    // can follow an outage of days (design.md, decision 16).
    private static readonly TimeSpan ExecutedStopsBack = TimeSpan.FromDays(7);

    private readonly Lock _lock = new Lock();
    private readonly Dictionary<string, (DateTimeOffset At, ShareTradingStatus Status)> _statuses = new Dictionary<string, (DateTimeOffset At, ShareTradingStatus Status)>(StringComparer.Ordinal);

    public async Task<decimal?> LastPriceAsync(ExchangeCredentials credentials, string uid, CancellationToken cancellationToken)
    {
        var request = new GetLastPricesRequest();
        request.InstrumentId.Add(uid);
        GetLastPricesResponse answer = await ReadAsync(credentials, TInvestGroup.MarketData, "GetLastPrices", options => clients.MarketData.GetLastPricesAsync(request, options), cancellationToken);
        decimal price = TInvestUnits.Of(answer.LastPrices.FirstOrDefault(last => last.InstrumentUid == uid || last.InstrumentUid.Length == 0)?.Price);
        return price > 0m ? price : null;
    }

    public async Task<ShareTradingStatus> TradingStatusAsync(ExchangeCredentials credentials, string uid, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_statuses.TryGetValue(uid, out (DateTimeOffset At, ShareTradingStatus Status) kept) && time.GetUtcNow() - kept.At < trading.StatusCache)
            {
                return kept.Status;
            }
        }

        var request = new GetTradingStatusRequest { InstrumentId = uid };
        GetTradingStatusResponse answer = await ReadAsync(credentials, TInvestGroup.MarketData, "GetTradingStatus", options => clients.MarketData.GetTradingStatusAsync(request, options), cancellationToken);
        var status = new ShareTradingStatus(answer.TradingStatus == SecurityTradingStatus.NormalTrading, answer.ApiTradeAvailableFlag, answer.MarketOrderAvailableFlag);
        lock (_lock)
        {
            _statuses[uid] = (time.GetUtcNow(), status);
        }

        return status;
    }

    public async Task<IReadOnlyList<ExchangePosition>> PositionsAsync(ExchangeCredentials credentials, CancellationToken cancellationToken)
    {
        var request = new PositionsRequest { AccountId = Account(credentials) };
        PositionsResponse answer = await ReadAsync(credentials, TInvestGroup.Operations, "GetPositions", options => clients.Operations.GetPositionsAsync(request, options), cancellationToken);
        return [.. TInvestMessages.Positions(answer.Securities, false)];
    }

    public async Task<long> MaxShortLotsAsync(ExchangeCredentials credentials, string uid, decimal price, CancellationToken cancellationToken)
    {
        var request = new GetMaxLotsRequest { AccountId = Account(credentials), InstrumentId = uid, Price = TInvestUnits.Quote(price) };
        GetMaxLotsResponse answer = await ReadAsync(credentials, TInvestGroup.Orders, "GetMaxLots", options => clients.Orders.GetMaxLotsAsync(request, options), cancellationToken);
        return answer.SellMarginLimits?.SellMaxLots ?? 0;
    }

    public Task<ExchangeAnswer> PostOrderAsync(ExchangeCredentials credentials, BrokerOrder order, CancellationToken cancellationToken)
    {
        var request = new PostOrderRequest
        {
            InstrumentId = order.Uid,
            Quantity = order.Lots,
            Direction = order.Side == TradeSide.Long ? OrderDirection.Buy : OrderDirection.Sell,
            AccountId = Account(credentials),
            OrderType = OrderType.Market,
            OrderId = order.RequestId.ToString(),
            ConfirmMarginTrade = order.ConfirmMargin
        };
        return WriteAsync(
            credentials,
            TInvestGroup.Orders,
            "PostOrder",
            options => clients.Orders.PostOrderAsync(request, options),
            answer => answer.OrderId,
            token => DuplicateOrderAsync(credentials, order.RequestId, token),
            cancellationToken);
    }

    public Task<BrokerOrderState?> OrderStateAsync(ExchangeCredentials credentials, Guid requestId, decimal lot, CancellationToken cancellationToken)
    {
        return ReadStateAsync(credentials, requestId, lot, true, cancellationToken);
    }

    public async Task<IReadOnlyList<BrokerStopOrder>> StopOrdersAsync(ExchangeCredentials credentials, bool executed, CancellationToken cancellationToken)
    {
        var request = new GetStopOrdersRequest
        {
            AccountId = Account(credentials),
            Status = executed ? StopOrderStatusOption.StopOrderStatusExecuted : StopOrderStatusOption.StopOrderStatusActive
        };
        if (executed)
        {
            DateTimeOffset now = time.GetUtcNow();
            request.From = Timestamp.FromDateTimeOffset(now - ExecutedStopsBack);
            request.To = Timestamp.FromDateTimeOffset(now);
        }

        GetStopOrdersResponse answer = await ReadAsync(credentials, TInvestGroup.Orders, "GetStopOrders", options => clients.StopOrders.GetStopOrdersAsync(request, options), cancellationToken);
        return [.. answer.StopOrders.Select(Stop)];
    }

    public Task<ExchangeAnswer> PostStopOrderAsync(ExchangeCredentials credentials, BrokerStopOrderRequest order, CancellationToken cancellationToken)
    {
        var request = new PostStopOrderRequest
        {
            InstrumentId = order.Uid,
            Quantity = order.Lots,
            StopPrice = TInvestUnits.Quote(order.StopPrice),
            Direction = order.Side == TradeSide.Long ? StopOrderDirection.Buy : StopOrderDirection.Sell,
            AccountId = Account(credentials),
            ExpirationType = StopOrderExpirationType.GoodTillCancel,
            StopOrderType = order.Kind switch
            {
                BrokerStopKind.StopLoss => StopOrderType.StopLoss,
                BrokerStopKind.TakeProfit => StopOrderType.TakeProfit,
                _ => throw new ArgumentException("Only a stop loss and a take profit go to the broker.", nameof(order))
            },
            ExchangeOrderType = ExchangeOrderType.Market,
            PriceType = PriceType.Currency,
            OrderId = order.RequestId.ToString(),
            ConfirmMarginTrade = order.ConfirmMargin
        };
        if (order.Kind == BrokerStopKind.TakeProfit)
        {
            request.TakeProfitType = TakeProfitType.Regular;
        }

        return WriteAsync(
            credentials,
            TInvestGroup.Orders,
            "PostStopOrder",
            options => clients.StopOrders.PostStopOrderAsync(request, options),
            answer => answer.StopOrderId,
            DuplicateStopAsync,
            cancellationToken);
    }

    public async Task<ExchangeAnswer> CancelStopOrderAsync(ExchangeCredentials credentials, string stopOrderId, CancellationToken cancellationToken)
    {
        var request = new CancelStopOrderRequest { AccountId = Account(credentials), StopOrderId = stopOrderId };
        try
        {
            await call.SendAsync(credentials, TInvestGroup.Orders, "CancelStopOrder", options => clients.StopOrders.CancelStopOrderAsync(request, options), cancellationToken);
            return new ExchangeAnswer(ExchangeAnswerKind.Accepted);
        }
        catch (TInvestFailure failure)
        {
            // Whether the stop order is final is told by reading it, not by a code (design.md, decision 6): a number for «already
            // cancelled» is not known, and a call that was not answered may have been done.
            IReadOnlyList<BrokerStopOrder> active;
            try
            {
                active = await StopOrdersAsync(credentials, false, cancellationToken);
            }
            catch (Exception exception) when (exception is ExchangeException and not ExchangeKeyRejectedException and not ExchangePausedException)
            {
                return Unknown();
            }

            return active.All(stop => stop.StopOrderId != stopOrderId)
                ? new ExchangeAnswer(ExchangeAnswerKind.Unchanged)
                : await AnswerAsync(failure, _ => Task.FromResult(Unknown()), cancellationToken);
        }
    }

    public async Task<IReadOnlyList<BrokerOperation>> OperationsAsync(ExchangeCredentials credentials, string? uid, DateTimeOffset from, CancellationToken cancellationToken)
    {
        var operations = new List<BrokerOperation>();
        DateTimeOffset to = time.GetUtcNow();
        string? cursor = null;
        for (int page = 0; page < OperationPages; page++)
        {
            var request = new GetOperationsByCursorRequest
            {
                AccountId = Account(credentials),
                From = Timestamp.FromDateTimeOffset(from),
                To = Timestamp.FromDateTimeOffset(to < from ? from : to),
                Limit = 1000,
                State = OperationState.Executed
            };
            if (uid is not null)
            {
                request.InstrumentId = uid;
            }

            if (cursor is not null)
            {
                request.Cursor = cursor;
            }

            GetOperationsByCursorResponse answer = await ReadAsync(credentials, TInvestGroup.Operations, "GetOperationsByCursor", options => clients.Operations.GetOperationsByCursorAsync(request, options), cancellationToken);
            operations.AddRange(answer.Items.Select(Operation));
            if (!answer.HasNext || string.IsNullOrEmpty(answer.NextCursor))
            {
                break;
            }

            cursor = answer.NextCursor;
        }

        return operations;
    }

    public async Task<decimal?> FeeRateAsync(ExchangeCredentials credentials, string uid, decimal price, decimal lot, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(price);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lot);
        long lots = Math.Max(1, (long)Math.Ceiling(ProbeValue / (price * lot)));
        var request = new GetOrderPriceRequest
        {
            AccountId = Account(credentials),
            InstrumentId = uid,
            Price = TInvestUnits.Quote(price),
            Direction = OrderDirection.Buy,
            Quantity = lots
        };
        GetOrderPriceResponse answer = await ReadAsync(credentials, TInvestGroup.Orders, "GetOrderPrice", options => clients.Orders.GetOrderPriceAsync(request, options), cancellationToken);
        decimal amount = TInvestUnits.Of(answer.InitialOrderAmount);
        return answer.DealCommission is null || amount <= 0m ? null : TInvestUnits.Of(answer.DealCommission) / amount;
    }

    // The state of an order by the key of its request. A sum of the stages that is not lots_executed is an answer not counted
    // yet: it is read again, not believed (design.md, decision 1).
    private async Task<BrokerOrderState?> ReadStateAsync(ExchangeCredentials credentials, Guid requestId, decimal lot, bool reread, CancellationToken cancellationToken)
    {
        var request = new GetOrderStateRequest
        {
            AccountId = Account(credentials),
            OrderId = requestId.ToString(),
            OrderIdType = OrderIdType.Request,
            PriceType = PriceType.Currency
        };
        for (int attempt = 0; ; attempt++)
        {
            OrderState state;
            try
            {
                state = await call.SendAsync(credentials, TInvestGroup.Orders, "GetOrderState", options => clients.Orders.GetOrderStateAsync(request, options), cancellationToken, ShareBrokerCodes.NotFound);
            }
            catch (TInvestFailure failure) when (failure.Code == ShareBrokerCodes.NotFound)
            {
                return null;
            }
            catch (TInvestFailure failure)
            {
                throw failure.Read;
            }

            if (reread && state.Stages.Sum(stage => stage.Quantity) != state.LotsExecuted && attempt < StageRereads)
            {
                await Task.Delay(StageRereadDelay, time, cancellationToken);
                continue;
            }

            return new BrokerOrderState(
                TInvestMessages.Update(requestId, state, lot),
                TInvestMessages.Fills(requestId, state, lot, false),
                Math.Abs(TInvestUnits.Of(state.ExecutedCommission)),
                false);
        }
    }

    private async Task<ExchangeAnswer> DuplicateOrderAsync(ExchangeCredentials credentials, Guid requestId, CancellationToken cancellationToken)
    {
        try
        {
            BrokerOrderState? state = await ReadStateAsync(credentials, requestId, 1m, false, cancellationToken);
            return state is null
                ? new ExchangeAnswer(ExchangeAnswerKind.Temporary, ShareBrokerCodes.Duplicate, TInvestRefusals.Reason(ShareBrokerCodes.Duplicate))
                : new ExchangeAnswer(ExchangeAnswerKind.Duplicate, ShareBrokerCodes.Duplicate, TInvestRefusals.Reason(ShareBrokerCodes.Duplicate), state.Update.OrderId);
        }
        catch (Exception exception) when (exception is ExchangeException and not ExchangeKeyRejectedException and not ExchangePausedException)
        {
            return new ExchangeAnswer(ExchangeAnswerKind.Temporary, ShareBrokerCodes.Duplicate, TInvestRefusals.Reason(ShareBrokerCodes.Duplicate));
        }
    }

    // A stop order has no read by the key of its request (fourth round of the review, findings 1 and 3): a repeat is told as
    // 30057 and nothing more. Which stop order the broker took is decided by the loop of the shares against the rows of every
    // trade of the account, not guessed here by the attributes.
    private static Task<ExchangeAnswer> DuplicateStopAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new ExchangeAnswer(ExchangeAnswerKind.Temporary, ShareBrokerCodes.Duplicate, TInvestRefusals.Reason(ShareBrokerCodes.Duplicate)));
    }

    private async Task<ExchangeAnswer> WriteAsync<TResponse>(
        ExchangeCredentials credentials,
        TInvestGroup group,
        string method,
        Func<CallOptions, AsyncUnaryCall<TResponse>> send,
        Func<TResponse, string?> orderId,
        Func<CancellationToken, Task<ExchangeAnswer>> duplicate,
        CancellationToken cancellationToken)
    {
        try
        {
            TResponse answer = await call.SendAsync(credentials, group, method, send, cancellationToken);
            return new ExchangeAnswer(ExchangeAnswerKind.Accepted, OrderId: orderId(answer));
        }
        catch (TInvestFailure failure)
        {
            return await AnswerAsync(failure, duplicate, cancellationToken);
        }
    }

    // The table of design.md, decision 14, for a write.
    private static async Task<ExchangeAnswer> AnswerAsync(TInvestFailure failure, Func<CancellationToken, Task<ExchangeAnswer>> duplicate, CancellationToken cancellationToken)
    {
        // A status without the number of the broker says nothing of the order — a proxy's HTTP 500, a reset stream —, so it is
        // an unknown outcome; only an argument or a precondition refused is a refusal for good (second round of the review,
        // finding 3).
        if (failure.Unknown || failure.Code is null && failure.Status is not (StatusCode.InvalidArgument or StatusCode.FailedPrecondition))
        {
            return Unknown();
        }

        string code = failure.Code ?? failure.Status.ToString();
        if (code == ShareBrokerCodes.Duplicate)
        {
            return await duplicate(cancellationToken);
        }

        return new ExchangeAnswer(TInvestRefusals.Temporary(code) ? ExchangeAnswerKind.Temporary : ExchangeAnswerKind.Refused, code, TInvestRefusals.Reason(code));
    }

    private static ExchangeAnswer Unknown()
    {
        return new ExchangeAnswer(ExchangeAnswerKind.Temporary, ShareBrokerCodes.Unknown, "исход неизвестен: брокер не ответил на запрос");
    }

    private async Task<TResponse> ReadAsync<TResponse>(
        ExchangeCredentials credentials,
        TInvestGroup group,
        string method,
        Func<CallOptions, AsyncUnaryCall<TResponse>> send,
        CancellationToken cancellationToken)
    {
        try
        {
            return await call.SendAsync(credentials, group, method, send, cancellationToken);
        }
        catch (TInvestFailure failure)
        {
            throw failure.Read;
        }
    }

    private static string Account(ExchangeCredentials credentials)
    {
        return credentials.BrokerAccount ?? throw new ArgumentException("The credentials name no account of the broker.", nameof(credentials));
    }

    private static BrokerStopOrder Stop(StopOrder stop)
    {
        return new BrokerStopOrder(
            stop.StopOrderId,
            stop.InstrumentUid,
            stop.OrderType switch
            {
                StopOrderType.StopLoss => BrokerStopKind.StopLoss,
                StopOrderType.TakeProfit => BrokerStopKind.TakeProfit,
                _ => BrokerStopKind.Other
            },
            stop.Direction == StopOrderDirection.Buy ? TradeSide.Long : TradeSide.Short,
            stop.LotsRequested,
            TInvestUnits.Of(stop.StopPrice),
            stop.Status switch
            {
                StopOrderStatusOption.StopOrderStatusActive => BrokerStopState.Active,
                StopOrderStatusOption.StopOrderStatusExecuted => BrokerStopState.Executed,
                StopOrderStatusOption.StopOrderStatusCanceled or StopOrderStatusOption.StopOrderStatusExpired => BrokerStopState.Cancelled,
                _ => BrokerStopState.Other
            },
            stop.HasExchangeOrderId && stop.ExchangeOrderId.Length > 0 ? stop.ExchangeOrderId : null,
            TInvestMessages.Time(stop.CreateDate) ?? DateTimeOffset.MinValue);
    }

    // The quantity of an operation is taken as shares, «единиц инструмента», and its number as the number of the order: both are
    // unverified (group 12).
    private static BrokerOperation Operation(OperationItem item)
    {
        return new BrokerOperation(
            item.Id,
            item.InstrumentUid.Length > 0 ? item.InstrumentUid : null,
            item.Type switch
            {
                OperationType.Buy => BrokerOperationKind.Buy,
                OperationType.Sell => BrokerOperationKind.Sell,
                OperationType.BuyMargin => BrokerOperationKind.MarginCallBuy,
                OperationType.SellMargin => BrokerOperationKind.MarginCallSell,
                OperationType.MarginFee => BrokerOperationKind.CarryFee,
                _ => BrokerOperationKind.Other
            },
            TInvestUnits.Of(item.Price),
            item.QuantityDone > 0 ? item.QuantityDone : item.Quantity,
            TInvestUnits.Of(item.Payment),
            item.Commission is null ? null : Math.Abs(TInvestUnits.Of(item.Commission)),
            TInvestMessages.Time(item.Date) ?? DateTimeOffset.MinValue,
            item.Id,
            [.. item.TradesInfo?.Trades.Select(trade => trade.Num) ?? []]);
    }
}
