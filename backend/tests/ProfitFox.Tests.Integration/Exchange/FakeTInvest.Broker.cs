using System.Threading.Channels;

using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;

using Grpc.Core;

using Tinkoff.InvestApi.V1;

using StreamOrder = Tinkoff.InvestApi.V1.OrderStateStreamResponse.Types.OrderState;

namespace ProfitFox.Tests.Integration.Exchange;

/// <summary>
///     What the broker does with a sell of shares the account does not hold, without the consent to an uncovered position: it
///     refuses it (<c>30034</c>) or executes it, opening a short. Not known before task 12.4, so a test goes through both.
/// </summary>
public enum FakeSellWithoutShares
{
    Refuse,
    Execute
}

/// <summary>
///     When the fee of an executed order appears in <c>executed_commission</c> of <c>GetOrderState</c>: with the order, after a
///     number of reads, or only when a test says so (<see cref="FakeTInvest.ReleaseFees" />). Not known before task 12.2.
/// </summary>
public enum FakeFeeAppears
{
    Immediately,
    AfterReads,
    ByCall
}

/// <summary>
///     What the broker answers to a second <c>PostOrder</c> with a key of idempotency it holds: the refusal <c>30057</c>, or
///     the order it took first. Not known before task 12.2.
/// </summary>
public enum FakeRepeatedKey
{
    Refuse30057,
    SameOrder
}

/// <summary>
///     The broker of the fake T-Invest (change take-moex-idea-trades, task 5.1): the books per account, the services that use
///     them and the switches of the behaviour that is not known. The quantities are those of the contract: the orders in lots,
///     the trades of the stream in shares, the stages of <c>GetOrderState</c> in lots, <c>balance</c> and <c>blocked</c> of the
///     positions in shares.
/// </summary>
public sealed partial class FakeTInvest
{
    private readonly HashSet<string> _rejected = new HashSet<string>(StringComparer.Ordinal);
    private readonly Dictionary<string, FakeShare> _shares = new Dictionary<string, FakeShare>(StringComparer.Ordinal);
    private readonly Dictionary<string, FakeBook> _books = new Dictionary<string, FakeBook>(StringComparer.Ordinal);
    private readonly List<Subscriber> _subscribers = [];
    private int _counter;
    private Metadata? _rateHeaders;

    /// <summary>
    ///     The fee of an order as a fraction of its value; the broker of the owner is not known before task 12.1.
    /// </summary>
    public decimal FeeRate { get; set; } = 0.0005m;

    /// <summary>
    ///     Whether the main session is open: it decides whether a stop order activates when
    ///     <see cref="StopsActivateOutsideSession" /> is off.
    /// </summary>
    public bool SessionOpen { get; set; } = true;

    /// <summary>
    ///     Whether the broker activates a stop order outside the main session (not known before task 12.4).
    /// </summary>
    public bool StopsActivateOutsideSession { get; set; } = true;

    /// <summary>
    ///     What a sell of shares the account does not hold does without the consent to an uncovered position.
    /// </summary>
    public FakeSellWithoutShares SellWithoutShares { get; set; } = FakeSellWithoutShares.Refuse;

    /// <summary>
    ///     When the fee of an executed order appears.
    /// </summary>
    public FakeFeeAppears FeeAppears { get; set; } = FakeFeeAppears.Immediately;

    /// <summary>
    ///     The reads of the state of an order after which its fee appears, with <see cref="FakeFeeAppears.AfterReads" />.
    /// </summary>
    public int FeeAfterReads { get; set; } = 2;

    /// <summary>
    ///     How many times <c>GetOrderState</c> answers «not found» (<c>50005</c>) to a new order the stream already told of.
    /// </summary>
    public int OrderStateNotFoundReads { get; set; }

    /// <summary>
    ///     Whether <c>GetOrderState</c> knows the orders of a day gone (<see cref="NextDay" />). The broker did not, for the
    ///     limit orders of v2; for the executed market orders it is not known.
    /// </summary>
    public bool YesterdaysOrdersKnown { get; set; }

    /// <summary>
    ///     What a second <c>PostOrder</c> with the same key does.
    /// </summary>
    public FakeRepeatedKey RepeatedKey { get; set; } = FakeRepeatedKey.Refuse30057;

    /// <summary>
    ///     Whether the exchange order a stop order places carries the key of the request of the stop order in
    ///     <c>order_request_id</c> (not known before task 12.4).
    /// </summary>
    public bool StopOrderCarriesRequestId { get; set; }

    /// <summary>
    ///     Whether the numbers of the trades of the stages of <c>GetOrderState</c> differ from those of the stream (not known
    ///     before task 12.2).
    /// </summary>
    public bool DifferentTradeIds { get; set; }

    /// <summary>
    ///     How many trades an order is executed in.
    /// </summary>
    public int TradesPerOrder { get; set; } = 1;

    /// <summary>
    ///     How many reads of the state of an order answer with the last stage missing, as an answer not counted yet.
    /// </summary>
    public int StageMismatchReads { get; set; }

    /// <summary>
    ///     Whether every order is refused with <c>30098</c>, as in the first minute of the session when the calendar of the
    ///     bench is open and the broker is not yet.
    /// </summary>
    public bool FirstMinuteOfSession { get; set; }

    /// <summary>
    ///     How many lots the broker would sell short, <c>GetMaxLots</c>.
    /// </summary>
    public long MaxShortLots { get; set; } = 1000;

    /// <summary>
    ///     The operations in a page of <c>GetOperationsByCursor</c>.
    /// </summary>
    public int OperationsPageSize { get; set; } = 1000;

    /// <summary>
    ///     The streams open now, of all three kinds.
    /// </summary>
    public int OpenStreams
    {
        get
        {
            lock (_gate)
            {
                return _subscribers.Count;
            }
        }
    }

    /// <summary>
    ///     How many streams were opened, of all three kinds.
    /// </summary>
    public int StreamsOpened { get; private set; }

    internal Metadata? RateHeaders => _rateHeaders;

    /// <summary>
    ///     A share of the exchange the broker knows: its <c>uid</c>, its ticker, its lot and its last price.
    /// </summary>
    public FakeTInvest Share(string uid, string ticker, int lot, decimal price)
    {
        lock (_gate)
        {
            _shares[uid] = new FakeShare(uid, ticker, lot) { Price = price };
        }

        return this;
    }

    /// <summary>
    ///     Sets the last price of a share and tells the streams of the prices.
    /// </summary>
    public FakeTInvest SetPrice(string uid, decimal price)
    {
        lock (_gate)
        {
            FakeShare share = _shares[uid];
            share.Price = price;
            Publish(StreamKind.Prices, null, new MarketDataResponse { LastPrice = new LastPrice { InstrumentUid = uid, Price = TInvestQuotation(price), Time = Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow) } }, uid);
        }

        return this;
    }

    /// <summary>
    ///     The word of the broker on the trading of a share, <c>GetTradingStatus</c>.
    /// </summary>
    public FakeTInvest TradingStatus(string uid, SecurityTradingStatus status, bool api = true, bool market = true)
    {
        lock (_gate)
        {
            FakeShare share = _shares[uid];
            share.Status = status;
            share.Api = api;
            share.Market = market;
        }

        return this;
    }

    /// <summary>
    ///     The securities of an account as <c>GetPositions</c> tells them, in shares; no stream hears of it.
    /// </summary>
    public FakeTInvest Security(string account, string uid, long balance, long blocked = 0)
    {
        lock (_gate)
        {
            Book(account).Securities[uid] = (balance, blocked);
        }

        return this;
    }

    /// <summary>
    ///     The securities of an account as the stream and the read tell them, in shares.
    /// </summary>
    public (long Balance, long Blocked) SecurityOf(string account, string uid)
    {
        lock (_gate)
        {
            return Book(account).Securities.GetValueOrDefault(uid);
        }
    }

    /// <summary>
    ///     Sets the securities of an account and tells the stream of the positions.
    /// </summary>
    public FakeTInvest Hold(string account, string uid, long balance, long blocked = 0)
    {
        lock (_gate)
        {
            Book(account).Securities[uid] = (balance, blocked);
            PublishPosition(account, uid);
        }

        return this;
    }

    /// <summary>
    ///     Every response carries the headers <c>x-ratelimit-limit</c> and <c>x-ratelimit-remaining</c>.
    /// </summary>
    public FakeTInvest RateLimitHeaders(long limit, long remaining)
    {
        _rateHeaders = new Metadata { { "x-ratelimit-limit", limit.ToString() }, { "x-ratelimit-remaining", remaining.ToString() } };
        return this;
    }

    /// <summary>
    ///     The token the broker does not take: every call and every stream with it is <c>UNAUTHENTICATED</c>.
    /// </summary>
    public FakeTInvest RejectToken(string token)
    {
        lock (_gate)
        {
            _rejected.Add($"Bearer {token}");
        }

        return this;
    }

    /// <summary>
    ///     The token the broker takes again.
    /// </summary>
    public FakeTInvest AcceptToken(string token)
    {
        lock (_gate)
        {
            _rejected.Remove($"Bearer {token}");
        }

        return this;
    }

    /// <summary>
    ///     The next <paramref name="times" /> calls of the method are refused with the status and the number, and then it answers
    ///     as before.
    /// </summary>
    public FakeTInvest RefuseNext(string method, StatusCode status, string detail, int times = 1)
    {
        lock (_gate)
        {
            Func<IMessage, ServerCallContext, Task<IMessage>> then = _answers[method];
            int left = times;
            _answers[method] = (request, context) =>
            {
                if (Interlocked.Decrement(ref left) >= 0)
                {
                    throw new RpcException(new Status(status, detail), new Metadata { { "message", BrokerText } });
                }

                return then(request, context);
            };
        }

        return this;
    }

    /// <summary>
    ///     The method is limited: <c>RESOURCE_EXHAUSTED</c> with the seconds of the reset in the trailer <c>x-ratelimit-reset</c>.
    /// </summary>
    public FakeTInvest RateLimited(string method, int? resetSeconds)
    {
        lock (_gate)
        {
            _answers[method] = (_, _) =>
            {
                var trailers = new Metadata { { "message", BrokerText } };
                if (resetSeconds is { } reset)
                {
                    trailers.Add("x-ratelimit-reset", reset.ToString());
                }

                throw new RpcException(new Status(StatusCode.ResourceExhausted, "80002"), trailers);
            };
        }

        return this;
    }

    /// <summary>
    ///     The method answers nothing for <paramref name="silence" /> after it has done what it was asked for: the order is at
    ///     the broker, the caller does not know.
    /// </summary>
    public FakeTInvest SilentAfterDoing(string method, TimeSpan silence)
    {
        lock (_gate)
        {
            Func<IMessage, ServerCallContext, Task<IMessage>> then = _answers[method];
            _answers[method] = async (request, context) =>
            {
                IMessage answer = await then(request, context);
                await Task.Delay(silence, context.CancellationToken);
                return answer;
            };
        }

        return this;
    }

    /// <summary>
    ///     A day goes by: the orders of the books become those of yesterday.
    /// </summary>
    public FakeTInvest NextDay()
    {
        lock (_gate)
        {
            foreach (FakeOrder order in _books.Values.SelectMany(book => book.Orders))
            {
                order.Yesterday = true;
            }
        }

        return this;
    }

    /// <summary>
    ///     The fees of the orders appear in <c>GetOrderState</c> from now on.
    /// </summary>
    public FakeTInvest ReleaseFees()
    {
        lock (_gate)
        {
            foreach (FakeOrder order in _books.Values.SelectMany(book => book.Orders))
            {
                order.FeeReleased = true;
            }
        }

        return this;
    }

    /// <summary>
    ///     The orders of an account as the broker holds them, for the assertions of a test.
    /// </summary>
    public IReadOnlyList<(string RequestId, string OrderId, OrderDirection Direction, long Lots, long LotsExecuted, bool Margin)> OrdersOf(string account)
    {
        lock (_gate)
        {
            return [.. Book(account).Orders.Select(order => (order.RequestId ?? "", order.OrderId, order.Direction, order.Lots, order.LotsExecuted, order.Margin))];
        }
    }

    /// <summary>
    ///     The number the broker gave the order of the key of a request; null for none.
    /// </summary>
    public string? OrderIdOf(string account, string requestId)
    {
        lock (_gate)
        {
            return Book(account).Orders.FirstOrDefault(order => order.RequestId == requestId)?.OrderId;
        }
    }

    /// <summary>
    ///     The stop orders of an account as the broker holds them.
    /// </summary>
    public IReadOnlyList<StopOrder> StopOrdersOf(string account)
    {
        lock (_gate)
        {
            return [.. Book(account).Stops.Select(Stop)];
        }
    }

    /// <summary>
    ///     A stop order goes off: the broker places a market order of the exchange for it, the stop order is executed and carries
    ///     the number of that order in <c>exchange_order_id</c>. Returns false when it did not go off — it is not active, the
    ///     session is closed and the broker does not activate outside it, or the sell was refused for the shares it needs.
    /// </summary>
    public bool TriggerStop(string account, string stopOrderId)
    {
        lock (_gate)
        {
            FakeBook book = Book(account);
            FakeStop? stop = book.Stops.FirstOrDefault(candidate => candidate.Id == stopOrderId && candidate.Status == StopOrderStatusOption.StopOrderStatusActive);
            if (stop is null || !SessionOpen && !StopsActivateOutsideSession)
            {
                return false;
            }

            FakeShare share = _shares[stop.Uid];
            OrderDirection direction = stop.Direction == StopOrderDirection.Buy ? OrderDirection.Buy : OrderDirection.Sell;
            if (direction == OrderDirection.Sell && stop.Lots * share.Lot > Math.Max(book.Securities.GetValueOrDefault(stop.Uid).Balance, 0) && !stop.ConfirmMargin && SellWithoutShares == FakeSellWithoutShares.Refuse)
            {
                stop.Status = StopOrderStatusOption.StopOrderStatusCanceled;
                return false;
            }

            FakeOrder order = NewOrder(account, book, share, direction, stop.Lots, StopOrderCarriesRequestId ? stop.RequestId : null, false);
            order.StopOrderId = stop.Id;
            Execute(book, share, order);
            stop.Status = StopOrderStatusOption.StopOrderStatusExecuted;
            stop.ExchangeOrderId = order.OrderId;
            return true;
        }
    }

    /// <summary>
    ///     The broker closes a position by force: an order marked <c>MARKER_MARGIN</c> that sells the whole long or buys the whole
    ///     short back, with the operation <c>SELL_MARGIN</c> or <c>BUY_MARGIN</c>.
    /// </summary>
    public void MarginCall(string account, string uid)
    {
        lock (_gate)
        {
            FakeBook book = Book(account);
            FakeShare share = _shares[uid];
            long balance = book.Securities.GetValueOrDefault(uid).Balance;
            if (balance == 0)
            {
                return;
            }

            FakeOrder order = NewOrder(account, book, share, balance > 0 ? OrderDirection.Sell : OrderDirection.Buy, Math.Abs(balance) / share.Lot, null, true);
            Execute(book, share, order);
        }
    }

    /// <summary>
    ///     The broker charges the carry of a short: an operation <c>MARGIN_FEE</c>.
    /// </summary>
    public void CarryFee(string account, string uid, decimal amount, DateTimeOffset time)
    {
        lock (_gate)
        {
            Book(account).Operations.Add(new OperationItem
            {
                Id = NextId("op"),
                BrokerAccountId = account,
                InstrumentUid = uid,
                Type = OperationType.MarginFee,
                State = OperationState.Executed,
                Date = Timestamp.FromDateTimeOffset(time),
                Payment = Rubles(-amount)
            });
        }
    }

    /// <summary>
    ///     Ends every open stream: normally, or with the status given.
    /// </summary>
    public void BreakStreams(StatusCode? failure = null)
    {
        lock (_gate)
        {
            foreach (Subscriber subscriber in _subscribers)
            {
                subscriber.Failure = failure;
                subscriber.Messages.Writer.TryComplete();
            }
        }
    }

    /// <summary>
    ///     Every open stream gets a ping.
    /// </summary>
    public void Ping()
    {
        lock (_gate)
        {
            var ping = new Ping { Time = Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow) };
            Publish(StreamKind.Orders, null, new OrderStateStreamResponse { Ping = ping });
            Publish(StreamKind.Positions, null, new PositionsStreamResponse { Ping = ping });
            Publish(StreamKind.Prices, null, new MarketDataResponse { Ping = ping });
        }
    }

    /// <summary>
    ///     Sends the stream of the orders of the account a message as it is; for a message the bench cannot tell.
    /// </summary>
    public void Say(string account, OrderStateStreamResponse message)
    {
        lock (_gate)
        {
            Publish(StreamKind.Orders, account, message);
        }
    }

    /// <summary>
    ///     The streams of the orders and of the positions of the account hear of the order of the broker as they would: its state,
    ///     and its fills.
    /// </summary>
    public void SayOrder(string account, string requestId)
    {
        lock (_gate)
        {
            FakeOrder order = Book(account).Orders.First(candidate => candidate.RequestId == requestId);
            Publish(StreamKind.Orders, account, new OrderStateStreamResponse { OrderState = StreamState(order, true) });
        }
    }

    // The broker of the fake as the answers of its methods.
    private void BrokerDefaults()
    {
        Compute("PostOrder", PostOrder);
        Compute("GetOrderState", GetOrderState);
        Compute("GetMaxLots", _ => new GetMaxLotsResponse { Currency = "rub", SellMarginLimits = new GetMaxLotsResponse.Types.SellLimitsView { SellMaxLots = MaxShortLots } });
        Compute("GetOrderPrice", GetOrderPrice);
        Compute("PostStopOrder", PostStopOrder);
        Compute("GetStopOrders", GetStopOrders);
        Compute("CancelStopOrder", CancelStopOrder);
        Compute("GetLastPrices", GetLastPrices);
        Compute("GetTradingStatus", GetTradingStatus);
        Compute("GetOperationsByCursor", GetOperationsByCursor);
        Compute("OrderStateStream", _ => new Empty());
        Compute("PositionsStream", _ => new Empty());
        Compute("MarketDataServerSideStream", _ => new Empty());
    }

    private void Compute(string method, Func<IMessage, IMessage> answer)
    {
        _answers[method] = (request, _) => Task.FromResult(answer(request));
    }

    // A refusal of the broker: the status, the number in the detail and the text in the trailer.
    private static RpcException Refusal(StatusCode status, string number)
    {
        return new RpcException(new Status(status, number), new Metadata { { "message", BrokerText } });
    }

    private string NextId(string prefix)
    {
        return $"{prefix}{Interlocked.Increment(ref _counter)}";
    }

    private FakeBook Book(string account)
    {
        if (!_books.TryGetValue(account, out FakeBook? book))
        {
            book = new FakeBook();
            _books[account] = book;
        }

        return book;
    }

    private FakeShare? ShareOf(string uid)
    {
        return _shares.GetValueOrDefault(uid);
    }

    internal PositionsResponse WithSecurities(string account, PositionsResponse answer)
    {
        lock (_gate)
        {
            PositionsResponse clone = answer.Clone();
            foreach ((string uid, (long balance, long blocked)) in Book(account).Securities)
            {
                clone.Securities.Add(Security(uid, balance, blocked));
            }

            return clone;
        }
    }

    private PositionsSecurities Security(string uid, long balance, long blocked)
    {
        return new PositionsSecurities { InstrumentUid = uid, Ticker = _shares.GetValueOrDefault(uid)?.Ticker ?? "", InstrumentType = "share", Balance = balance, Blocked = blocked };
    }

    private IMessage PostOrder(IMessage message)
    {
        var request = (PostOrderRequest)message;
        lock (_gate)
        {
            if (FirstMinuteOfSession)
            {
                throw Refusal(StatusCode.InvalidArgument, "30098");
            }

            FakeShare share = ShareOf(request.InstrumentId) ?? throw Refusal(StatusCode.InvalidArgument, "30052");
            FakeBook book = Book(request.AccountId);
            if (book.Orders.FirstOrDefault(order => order.RequestId == request.OrderId) is { } known)
            {
                return RepeatedKey == FakeRepeatedKey.SameOrder ? OrderResponse(known) : throw Refusal(StatusCode.InvalidArgument, "30057");
            }

            if (request.Direction == OrderDirection.Sell && request.Quantity * share.Lot > Math.Max(book.Securities.GetValueOrDefault(request.InstrumentId).Balance, 0)
                                                         && !request.ConfirmMarginTrade && SellWithoutShares == FakeSellWithoutShares.Refuse)
            {
                throw Refusal(StatusCode.InvalidArgument, "30034");
            }

            FakeOrder order = NewOrder(request.AccountId, book, share, request.Direction, request.Quantity, request.OrderId, false);
            Execute(book, share, order);
            return OrderResponse(order);
        }
    }

    private FakeOrder NewOrder(string account, FakeBook book, FakeShare share, OrderDirection direction, long lots, string? requestId, bool margin)
    {
        var order = new FakeOrder
        {
            OrderId = NextId("ord"),
            RequestId = requestId,
            Account = account,
            Uid = share.Uid,
            Direction = direction,
            Lots = lots,
            Margin = margin,
            At = DateTimeOffset.UtcNow
        };
        book.Orders.Add(order);
        return order;
    }

    // Executes a market order whole at the last price: the stream hears of the order new and then of it done, the securities and
    // the operations change.
    private void Execute(FakeBook book, FakeShare share, FakeOrder order)
    {
        Publish(StreamKind.Orders, order.Account, new OrderStateStreamResponse { OrderState = StreamState(order, false) });
        int trades = Math.Max(1, Math.Min(TradesPerOrder, (int)Math.Min(order.Lots, int.MaxValue)));
        long done = 0;
        for (int index = 0; index < trades; index++)
        {
            long lots = index == trades - 1 ? order.Lots - done : order.Lots / trades;
            done += lots;
            string number = NextId("trade");
            order.Trades.Add(new FakeTrade(DifferentTradeIds ? $"g{number}" : number, number, share.Price, lots, DateTimeOffset.UtcNow));
        }

        order.LotsExecuted = order.Lots;
        order.Status = OrderExecutionReportStatus.ExecutionReportStatusFill;
        long shares = order.Lots * share.Lot;
        (long balance, long blocked) = book.Securities.GetValueOrDefault(order.Uid);
        book.Securities[order.Uid] = (order.Direction == OrderDirection.Buy ? balance + shares : balance - shares, blocked);
        decimal amount = shares * share.Price;
        order.Fee = Math.Round(amount * FeeRate, 2);
        book.Operations.Add(new OperationItem
        {
            Id = order.OrderId,
            BrokerAccountId = order.Account,
            InstrumentUid = order.Uid,
            Type = order.Margin ? order.Direction == OrderDirection.Buy ? OperationType.BuyMargin : OperationType.SellMargin : order.Direction == OrderDirection.Buy ? OperationType.Buy : OperationType.Sell,
            State = OperationState.Executed,
            Date = Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow),
            Price = Rubles(share.Price),
            Payment = Rubles(order.Direction == OrderDirection.Buy ? -amount : amount),
            Commission = Rubles(-order.Fee),
            Quantity = shares,
            QuantityDone = shares,
            TradesInfo = new OperationItemTrades { Trades = { order.Trades.Select(trade => new OperationItemTrade { Num = trade.StageId, Quantity = trade.Lots * share.Lot, Price = Rubles(trade.Price) }) } }
        });
        Publish(StreamKind.Orders, order.Account, new OrderStateStreamResponse { OrderState = StreamState(order, true) });
        PublishPosition(order.Account, order.Uid);
    }

    private StreamOrder StreamState(FakeOrder order, bool done)
    {
        FakeShare share = _shares[order.Uid];
        var state = new StreamOrder
        {
            OrderId = order.OrderId,
            ExecutionReportStatus = done ? OrderExecutionReportStatus.ExecutionReportStatusFill : OrderExecutionReportStatus.ExecutionReportStatusNew,
            Ticker = share.Ticker,
            ClassCode = "TQBR",
            LotSize = share.Lot,
            Direction = order.Direction,
            OrderType = OrderType.Market,
            AccountId = order.Account,
            Currency = "rub",
            LotsRequested = order.Lots,
            LotsExecuted = done ? order.Lots : 0,
            LotsLeft = done ? 0 : order.Lots,
            InstrumentUid = order.Uid,
            CreatedAt = Timestamp.FromDateTimeOffset(order.At)
        };
        if (order.RequestId is not null)
        {
            state.OrderRequestId = order.RequestId;
        }

        if (order.Margin)
        {
            state.Marker = OrderStateStreamResponse.Types.MarkerType.MarkerMargin;
        }

        if (done)
        {
            // The trades of the stream are in shares.
            state.Trades.AddRange(order.Trades.Select(trade => new OrderTrade { TradeId = trade.StreamId, Quantity = trade.Lots * share.Lot, Price = TInvestQuotation(trade.Price), DateTime = Timestamp.FromDateTimeOffset(trade.At) }));
        }

        return state;
    }

    private void PublishPosition(string account, string uid)
    {
        (long balance, long blocked) = Book(account).Securities.GetValueOrDefault(uid);
        var data = new PositionData { AccountId = account, Date = Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow) };
        data.Securities.Add(Security(uid, balance, blocked));
        Publish(StreamKind.Positions, account, new PositionsStreamResponse { Position = data });
    }

    private bool FeeKnown(FakeOrder order)
    {
        return order.FeeReleased || FeeAppears switch
        {
            FakeFeeAppears.Immediately => true,
            FakeFeeAppears.AfterReads => order.Reads >= FeeAfterReads,
            _ => false
        };
    }

    private PostOrderResponse OrderResponse(FakeOrder order)
    {
        var response = new PostOrderResponse
        {
            OrderId = order.OrderId,
            ExecutionReportStatus = order.Status,
            LotsRequested = order.Lots,
            LotsExecuted = order.LotsExecuted,
            ExecutedCommission = Rubles(FeeKnown(order) ? order.Fee : 0m),
            InstrumentUid = order.Uid,
            Direction = order.Direction,
            OrderType = OrderType.Market
        };
        if (order.RequestId is not null)
        {
            response.OrderRequestId = order.RequestId;
        }

        return response;
    }

    private IMessage GetOrderState(IMessage message)
    {
        var request = (GetOrderStateRequest)message;
        lock (_gate)
        {
            FakeOrder? order = Book(request.AccountId).Orders.FirstOrDefault(candidate => request.OrderIdType == OrderIdType.Request ? candidate.RequestId == request.OrderId : candidate.OrderId == request.OrderId);
            if (order is null || order.Yesterday && !YesterdaysOrdersKnown || ++order.Seen <= OrderStateNotFoundReads)
            {
                throw Refusal(StatusCode.NotFound, "50005");
            }

            order.Reads++;
            FakeShare share = _shares[order.Uid];
            var state = new OrderState
            {
                OrderId = order.OrderId,
                ExecutionReportStatus = order.Status,
                LotsRequested = order.Lots,
                LotsExecuted = order.LotsExecuted,
                ExecutedCommission = Rubles(FeeKnown(order) ? order.Fee : 0m),
                Direction = order.Direction,
                InstrumentUid = order.Uid,
                OrderType = OrderType.Market,
                OrderDate = Timestamp.FromDateTimeOffset(order.At),
                Currency = "rub",
                Ticker = share.Ticker
            };
            if (order.RequestId is not null)
            {
                state.OrderRequestId = order.RequestId;
            }

            // The stages are in lots.
            IEnumerable<FakeTrade> stages = order.Reads <= StageMismatchReads ? order.Trades.Take(Math.Max(order.Trades.Count - 1, 0)) : order.Trades;
            state.Stages.AddRange(stages.Select(trade => new OrderStage { TradeId = trade.StageId, Quantity = trade.Lots, Price = Rubles(trade.Price), ExecutionTime = Timestamp.FromDateTimeOffset(trade.At) }));
            return state;
        }
    }

    private IMessage GetOrderPrice(IMessage message)
    {
        var request = (GetOrderPriceRequest)message;
        lock (_gate)
        {
            FakeShare share = ShareOf(request.InstrumentId) ?? throw Refusal(StatusCode.InvalidArgument, "30052");
            decimal amount = request.Quantity * share.Lot * TInvestPrice(request.Price);
            return new GetOrderPriceResponse
            {
                InitialOrderAmount = Rubles(amount),
                TotalOrderAmount = Rubles(amount),
                LotsRequested = request.Quantity,
                DealCommission = Rubles(Math.Round(amount * FeeRate, 2))
            };
        }
    }

    private IMessage PostStopOrder(IMessage message)
    {
        var request = (PostStopOrderRequest)message;
        lock (_gate)
        {
            FakeShare share = ShareOf(request.InstrumentId) ?? throw Refusal(StatusCode.InvalidArgument, "30052");
            FakeBook book = Book(request.AccountId);
            if (book.Stops.Any(stop => stop.RequestId == request.OrderId))
            {
                throw Refusal(StatusCode.InvalidArgument, "30057");
            }

            var stop = new FakeStop
            {
                Id = NextId("stop"),
                RequestId = request.OrderId,
                Uid = share.Uid,
                Kind = request.StopOrderType,
                Direction = request.Direction,
                Lots = request.Quantity,
                StopPrice = TInvestPrice(request.StopPrice),
                ConfirmMargin = request.ConfirmMarginTrade,
                At = DateTimeOffset.UtcNow
            };
            book.Stops.Add(stop);
            return new PostStopOrderResponse { StopOrderId = stop.Id, OrderRequestId = request.OrderId };
        }
    }

    private StopOrder Stop(FakeStop stop)
    {
        var order = new StopOrder
        {
            StopOrderId = stop.Id,
            LotsRequested = stop.Lots,
            Direction = stop.Direction,
            Currency = "rub",
            OrderType = stop.Kind,
            CreateDate = Timestamp.FromDateTimeOffset(stop.At),
            StopPrice = Rubles(stop.StopPrice),
            InstrumentUid = stop.Uid,
            Status = stop.Status,
            ExchangeOrderType = ExchangeOrderType.Market,
            Ticker = _shares.GetValueOrDefault(stop.Uid)?.Ticker ?? ""
        };
        if (stop.ExchangeOrderId is not null)
        {
            order.ExchangeOrderId = stop.ExchangeOrderId;
        }

        return order;
    }

    private IMessage GetStopOrders(IMessage message)
    {
        var request = (GetStopOrdersRequest)message;
        lock (_gate)
        {
            var answer = new GetStopOrdersResponse();
            answer.StopOrders.AddRange(Book(request.AccountId).Stops.Where(stop => request.Status is StopOrderStatusOption.StopOrderStatusAll or StopOrderStatusOption.StopOrderStatusUnspecified || stop.Status == request.Status).Select(Stop));
            return answer;
        }
    }

    private IMessage CancelStopOrder(IMessage message)
    {
        var request = (CancelStopOrderRequest)message;
        lock (_gate)
        {
            FakeStop? stop = Book(request.AccountId).Stops.FirstOrDefault(candidate => candidate.Id == request.StopOrderId);
            if (stop is null || stop.Status != StopOrderStatusOption.StopOrderStatusActive)
            {
                throw Refusal(StatusCode.InvalidArgument, "30061");
            }

            stop.Status = StopOrderStatusOption.StopOrderStatusCanceled;
            return new CancelStopOrderResponse { Time = Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow) };
        }
    }

    private IMessage GetLastPrices(IMessage message)
    {
        var request = (GetLastPricesRequest)message;
        lock (_gate)
        {
            var answer = new GetLastPricesResponse();
            foreach (string id in request.InstrumentId)
            {
                if (ShareOf(id) is { } share)
                {
                    answer.LastPrices.Add(new LastPrice { InstrumentUid = share.Uid, Ticker = share.Ticker, Price = TInvestQuotation(share.Price), Time = Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow) });
                }
            }

            return answer;
        }
    }

    private IMessage GetTradingStatus(IMessage message)
    {
        var request = (GetTradingStatusRequest)message;
        lock (_gate)
        {
            FakeShare share = ShareOf(request.InstrumentId) ?? throw Refusal(StatusCode.NotFound, "50002");
            return new GetTradingStatusResponse
            {
                InstrumentUid = share.Uid,
                Ticker = share.Ticker,
                TradingStatus = share.Status,
                LimitOrderAvailableFlag = share.Api,
                MarketOrderAvailableFlag = share.Market,
                ApiTradeAvailableFlag = share.Api
            };
        }
    }

    private IMessage GetOperationsByCursor(IMessage message)
    {
        var request = (GetOperationsByCursorRequest)message;
        lock (_gate)
        {
            var from = request.From.ToDateTimeOffset();
            var to = request.To.ToDateTimeOffset();
            OperationItem[] matching =
            [
                .. Book(request.AccountId).Operations.Where(operation => (!request.HasInstrumentId || operation.InstrumentUid == request.InstrumentId)
                                                                         && operation.Date.ToDateTimeOffset() >= from && operation.Date.ToDateTimeOffset() <= to)
            ];
            int start = request.HasCursor && int.TryParse(request.Cursor, out int at) ? at : 0;
            int size = request.HasLimit ? Math.Min(request.Limit, OperationsPageSize) : OperationsPageSize;
            var answer = new GetOperationsByCursorResponse { HasNext = start + size < matching.Length, NextCursor = (start + size).ToString() };
            answer.Items.AddRange(matching.Skip(start).Take(size));
            return answer;
        }
    }

    // Opens a stream of a kind: the checks of any call, the answer a test gave the method, then the first messages and every
    // message published after, until the stream is broken or the call ends.
    internal async Task Serve<TResponse>(
        string method,
        IMessage request,
        ServerCallContext context,
        StreamKind kind,
        string? account,
        IReadOnlySet<string> uids,
        Func<IEnumerable<TResponse>> first,
        IServerStreamWriter<TResponse> writer)
        where TResponse : class, IMessage
    {
        Func<IMessage, ServerCallContext, Task<IMessage>> answer = Begin(method, request, context);
        await answer(request, context);
        var subscriber = new Subscriber(kind, account, uids);
        IReadOnlyList<TResponse> opening;
        lock (_gate)
        {
            opening = [.. first()];
            _subscribers.Add(subscriber);
            StreamsOpened++;
        }

        try
        {
            foreach (TResponse message in opening)
            {
                await writer.WriteAsync(message, context.CancellationToken);
            }

            while (await subscriber.Messages.Reader.WaitToReadAsync(context.CancellationToken))
            {
                while (subscriber.Messages.Reader.TryRead(out IMessage? message))
                {
                    await writer.WriteAsync((TResponse)message, context.CancellationToken);
                }
            }

            if (subscriber.Failure is { } failure)
            {
                throw new RpcException(new Status(failure, "broken by the test"));
            }
        }
        finally
        {
            lock (_gate)
            {
                _subscribers.Remove(subscriber);
            }
        }
    }

    internal IEnumerable<OrderStateStreamResponse> OrdersOpening()
    {
        yield return new OrderStateStreamResponse { Subscription = new SubscriptionResponse { Status = ResultSubscriptionStatus.Ok, StreamId = NextId("stream") } };
    }

    internal IEnumerable<PositionsStreamResponse> PositionsOpening(PositionsStreamRequest request)
    {
        var accounts = new PositionsSubscriptionResult { StreamId = NextId("stream") };
        foreach (string account in request.Accounts)
        {
            accounts.Accounts.Add(new PositionsSubscriptionStatus { AccountId = account, SubscriptionStatus = PositionsAccountSubscriptionStatus.PositionsSubscriptionStatusSuccess });
        }

        yield return new PositionsStreamResponse { Subscriptions = accounts };
        if (request.WithInitialPositions && request.Accounts.FirstOrDefault() is { } first)
        {
            var initial = new PositionsResponse { AccountId = first };
            foreach ((string uid, (long balance, long blocked)) in Book(first).Securities)
            {
                initial.Securities.Add(Security(uid, balance, blocked));
            }

            yield return new PositionsStreamResponse { InitialPositions = initial };
        }
    }

    internal IEnumerable<MarketDataResponse> PricesOpening(IEnumerable<string> uids)
    {
        var answer = new SubscribeLastPriceResponse();
        foreach (string uid in uids)
        {
            answer.LastPriceSubscriptions.Add(new LastPriceSubscription { InstrumentUid = uid, SubscriptionStatus = _shares.ContainsKey(uid) ? SubscriptionStatus.Success : SubscriptionStatus.InstrumentNotFound });
        }

        yield return new MarketDataResponse { SubscribeLastPriceResponse = answer };
    }

    private void Publish(StreamKind kind, string? account, IMessage message, string? uid = null)
    {
        foreach (Subscriber subscriber in _subscribers)
        {
            if (subscriber.Kind == kind && (account is null || subscriber.Account == account) && (uid is null || subscriber.Uids.Contains(uid)))
            {
                subscriber.Messages.Writer.TryWrite(message);
            }
        }
    }

    private static Quotation TInvestQuotation(decimal value)
    {
        long units = (long)decimal.Truncate(value);
        return new Quotation { Units = units, Nano = (int)decimal.Round((value - units) * 1_000_000_000m) };
    }

    private static decimal TInvestPrice(Quotation? quotation)
    {
        return quotation is null ? 0m : quotation.Units + (quotation.Nano / 1_000_000_000m);
    }

    internal enum StreamKind
    {
        Orders,
        Positions,
        Prices
    }

    private sealed class Subscriber(StreamKind kind, string? account, IReadOnlySet<string> uids)
    {
        public StreamKind Kind { get; } = kind;

        public string? Account { get; } = account;

        public IReadOnlySet<string> Uids { get; } = uids;

        public Channel<IMessage> Messages { get; } = Channel.CreateUnbounded<IMessage>();

        public StatusCode? Failure { get; set; }
    }

    private sealed class FakeShare(string uid, string ticker, int lot)
    {
        public string Uid { get; } = uid;

        public string Ticker { get; } = ticker;

        public int Lot { get; } = lot;

        public decimal Price { get; set; }

        public SecurityTradingStatus Status { get; set; } = SecurityTradingStatus.NormalTrading;

        public bool Api { get; set; } = true;

        public bool Market { get; set; } = true;
    }

    private sealed class FakeBook
    {
        public Dictionary<string, (long Balance, long Blocked)> Securities { get; } = new Dictionary<string, (long Balance, long Blocked)>(StringComparer.Ordinal);

        public List<FakeOrder> Orders { get; } = [];

        public List<FakeStop> Stops { get; } = [];

        public List<OperationItem> Operations { get; } = [];
    }

    private sealed record FakeTrade(string StageId, string StreamId, decimal Price, long Lots, DateTimeOffset At);

    private sealed class FakeOrder
    {
        public string OrderId { get; init; } = "";

        public string? RequestId { get; init; }

        public string Account { get; init; } = "";

        public string Uid { get; init; } = "";

        public OrderDirection Direction { get; init; }

        public long Lots { get; init; }

        public long LotsExecuted { get; set; }

        public OrderExecutionReportStatus Status { get; set; } = OrderExecutionReportStatus.ExecutionReportStatusNew;

        public bool Margin { get; init; }

        public string? StopOrderId { get; set; }

        public DateTimeOffset At { get; init; }

        public bool Yesterday { get; set; }

        public int Seen { get; set; }

        public int Reads { get; set; }

        public bool FeeReleased { get; set; }

        public decimal Fee { get; set; }

        public List<FakeTrade> Trades { get; } = [];
    }

    private sealed class FakeStop
    {
        public string Id { get; init; } = "";

        public string RequestId { get; init; } = "";

        public string Uid { get; init; } = "";

        public StopOrderType Kind { get; init; }

        public StopOrderDirection Direction { get; init; }

        public long Lots { get; init; }

        public decimal StopPrice { get; init; }

        public bool ConfirmMargin { get; init; }

        public StopOrderStatusOption Status { get; set; } = StopOrderStatusOption.StopOrderStatusActive;

        public string? ExchangeOrderId { get; set; }

        public DateTimeOffset At { get; init; }
    }
}
