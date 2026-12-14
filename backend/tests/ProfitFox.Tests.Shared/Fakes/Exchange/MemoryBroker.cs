using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Tests.Shared.Fakes.Exchange;

/// <summary>
///     The broker T-Invest in memory for the tests of the loop of the shares (change take-moex-idea-trades, design.md,
///     decision 13): an order book per account with the key of the request, positions in shares, stop orders that a test
///     triggers, operations, a stream and the prices; strict where the broker is strict by its descriptions, and switched
///     where its behaviour is not known — whether a sell without shares is refused, when the fee comes, how many reads of a
///     new order answer «not found», whether an order answers at all.
/// </summary>
public sealed class MemoryBroker(TimeProvider? time = null) : IShareBroker, IShareBrokerStream, ISharePriceStream
{
    private readonly Lock _gate = new Lock();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<Guid, Order> _orders = [];
    private readonly List<StopOrder> _stops = [];
    private readonly List<Subscriber> _subscribers = [];
    private readonly List<PriceSubscriber> _priceSubscribers = [];
    private int _numbers;

    public Dictionary<string, decimal> Prices { get; } = new Dictionary<string, decimal>(StringComparer.Ordinal);

    public Dictionary<string, decimal> Lots { get; } = new Dictionary<string, decimal>(StringComparer.Ordinal);

    public Dictionary<string, ShareTradingStatus> Statuses { get; } = new Dictionary<string, ShareTradingStatus>(StringComparer.Ordinal);

    /// <summary>
    ///     The shares of each account, signed: below nought a short.
    /// </summary>
    public Dictionary<(string Account, string Uid), decimal> Holdings { get; } = [];

    public List<(string Account, BrokerOperation Operation)> Operations { get; } = [];

    public List<string> Calls { get; } = [];

    public long ShortLots { get; set; } = 1000;

    /// <summary>
    ///     The roubles of the account a buy may spend; null for no limit.
    /// </summary>
    public decimal? Rubles { get; set; }

    /// <summary>
    ///     Whether a sell without shares and without the consent to an uncovered position is executed — it opens a short — or
    ///     refused with 30034, as expected and not checked yet (design.md, group 12).
    /// </summary>
    public bool SellsWithoutShares { get; set; }

    /// <summary>
    ///     Whether an order is filled at once; otherwise a test fills it.
    /// </summary>
    public bool FillAtOnce { get; set; } = true;

    /// <summary>
    ///     How many reads of the state of each new order answer «not found» first.
    /// </summary>
    public int NotFoundReads { get; set; }

    /// <summary>
    ///     The fee the state of a filled order tells at once; null until a test tells it.
    /// </summary>
    public decimal? CommissionAtOnce { get; set; }

    /// <summary>
    ///     Whether the stream gets the orders, the fills and the positions as they change.
    /// </summary>
    public bool Streams { get; set; } = true;

    /// <summary>
    ///     The answers of the next market orders, in their order: an answer the fake gives instead of its own, with whether the
    ///     order goes into the book anyway (an answer lost on the way).
    /// </summary>
    public Queue<(ExchangeAnswer Answer, bool Placed)> PostAnswers { get; } = new Queue<(ExchangeAnswer, bool)>();

    /// <summary>
    ///     The answers of the next stop orders, in their order, instead of the fake's own.
    /// </summary>
    public Queue<ExchangeAnswer> StopAnswers { get; } = new Queue<ExchangeAnswer>();

    /// <summary>
    ///     How many next stop orders the broker places while their answer is lost: the caller hears an unknown outcome.
    /// </summary>
    public int LostStopAnswers { get; set; }

    /// <summary>
    ///     How many lots the stages of a state of an order show; null for all. Fewer than <c>lots_executed</c> is the answer
    ///     the broker had not counted up yet.
    /// </summary>
    public long? StageLots { get; set; }

    /// <summary>
    ///     How far the clock of the broker is from that of the bench in the dates of the stop orders.
    /// </summary>
    public TimeSpan StopClockSkew { get; set; }

    /// <summary>
    ///     Whether the stop orders come without their date, as the adapter tells an empty one.
    /// </summary>
    public bool StopDatesMissing { get; set; }

    /// <summary>
    ///     How many next cancels of stop orders get no answer.
    /// </summary>
    public int SilentCancels { get; set; }

    /// <summary>
    ///     The most stop-losses of one share of one account that were active at once since the broker started (change
    ///     edit-share-trade-stop-and-end, design.md, decision 2): a test sees whether a new stop-loss was placed before the
    ///     one it replaces was cancelled.
    /// </summary>
    public int MostStopLosses { get; private set; }

    /// <summary>
    ///     An exception a call throws by its name, e.g. a pause of the limiter or a broker that does not answer.
    /// </summary>
    public Func<string, Exception?> Fault { get; set; } = _ => null;

    public IReadOnlyList<BrokerStopOrder> Stops(bool active)
    {
        lock (_gate)
        {
            return [.. _stops.Where(stop => stop.State == (active ? BrokerStopState.Active : BrokerStopState.Executed)).Select(Told)];
        }
    }

    /// <summary>
    ///     Every stop order ever placed, whatever its state.
    /// </summary>
    public IReadOnlyList<BrokerStopOrder> AllStops()
    {
        lock (_gate)
        {
            return [.. _stops.Select(Told)];
        }
    }

    public IReadOnlyList<(Guid RequestId, BrokerOrder Order)> Orders()
    {
        lock (_gate)
        {
            return [.. _orders.Select(pair => (pair.Key, pair.Value.Request))];
        }
    }

    public Task<decimal?> LastPriceAsync(ExchangeCredentials credentials, string uid, CancellationToken cancellationToken)
    {
        Call(nameof(LastPriceAsync));
        lock (_gate)
        {
            return Task.FromResult(Prices.TryGetValue(uid, out decimal price) ? (decimal?)price : null);
        }
    }

    public Task<ShareTradingStatus> TradingStatusAsync(ExchangeCredentials credentials, string uid, CancellationToken cancellationToken)
    {
        Call(nameof(TradingStatusAsync));
        lock (_gate)
        {
            return Task.FromResult(Statuses.GetValueOrDefault(uid) ?? new ShareTradingStatus(true, true, true));
        }
    }

    public Task<IReadOnlyList<ExchangePosition>> PositionsAsync(ExchangeCredentials credentials, CancellationToken cancellationToken)
    {
        Call(nameof(PositionsAsync));
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<ExchangePosition>>([.. Holdings.Where(pair => pair.Key.Account == credentials.BrokerAccount && pair.Value != 0).Select(pair => Position(pair.Key.Uid, pair.Value))]);
        }
    }

    public Task<long> MaxShortLotsAsync(ExchangeCredentials credentials, string uid, decimal price, CancellationToken cancellationToken)
    {
        Call(nameof(MaxShortLotsAsync));
        return Task.FromResult(ShortLots);
    }

    public Task<ExchangeAnswer> PostOrderAsync(ExchangeCredentials credentials, BrokerOrder order, CancellationToken cancellationToken)
    {
        Call(nameof(PostOrderAsync));
        var messages = new List<ExchangeMessage>();
        ExchangeAnswer answer;
        lock (_gate)
        {
            if (_orders.TryGetValue(order.RequestId, out Order? known))
            {
                return Task.FromResult(new ExchangeAnswer(ExchangeAnswerKind.Duplicate, ShareBrokerCodes.Duplicate, null, known.OrderId));
            }

            (ExchangeAnswer Answer, bool Placed)? scripted = PostAnswers.Count > 0 ? PostAnswers.Dequeue() : null;
            if (scripted is { Placed: false } refused)
            {
                return Task.FromResult(refused.Answer);
            }

            string account = credentials.BrokerAccount!;
            decimal lot = Lots.GetValueOrDefault(order.Uid, 10m);
            decimal held = Holdings.GetValueOrDefault((account, order.Uid));
            decimal price = Prices.GetValueOrDefault(order.Uid);
            if (scripted is null && order.Side == TradeSide.Short && !order.ConfirmMargin && held < order.Lots * lot && !SellsWithoutShares)
            {
                return Task.FromResult(new ExchangeAnswer(ExchangeAnswerKind.Refused, "30034", "не хватает денег или бумаг (код 30034)"));
            }

            if (scripted is null && order.Side == TradeSide.Long && held >= 0 && Rubles is { } rubles && rubles < order.Lots * lot * price)
            {
                return Task.FromResult(new ExchangeAnswer(ExchangeAnswerKind.Refused, "30034", "не хватает денег или бумаг (код 30034)"));
            }

            var placed = new Order(account, order, $"o{++_numbers}", lot, NotFoundReads);
            _orders[order.RequestId] = placed;
            if (FillAtOnce)
            {
                messages.AddRange(Fill(placed, price, order.Lots));
            }

            answer = scripted?.Answer ?? new ExchangeAnswer(ExchangeAnswerKind.Accepted, null, null, placed.OrderId);
        }

        Push(messages);
        return Task.FromResult(answer);
    }

    /// <summary>
    ///     Fills an order a test holds: <paramref name="lots" /> at <paramref name="price" />.
    /// </summary>
    public void FillOrder(Guid requestId, decimal price, long lots)
    {
        List<ExchangeMessage> messages;
        lock (_gate)
        {
            messages = Fill(_orders[requestId], price, lots);
        }

        Push(messages);
    }

    /// <summary>
    ///     The fee of an order the broker tells later (design.md, decision 8).
    /// </summary>
    public void TellCommission(Guid requestId, decimal commission)
    {
        Order order;
        lock (_gate)
        {
            order = _orders[requestId];
            order.Commission = commission;
        }

        Push([new ExchangeFeeUpdate(order.Request.Uid, requestId.ToString(), commission)]);
    }

    /// <summary>
    ///     The exchange ends an order with the lots filled so far: the rest is withdrawn.
    /// </summary>
    public void EndOrder(Guid requestId)
    {
        ExchangeOrderUpdate update;
        lock (_gate)
        {
            Order order = _orders[requestId];
            order.Ended = true;
            update = order.Update(_time.GetUtcNow());
        }

        if (Streams)
        {
            Push([update]);
        }
    }

    /// <summary>
    ///     A stop order the owner places in the application of the broker; its number.
    /// </summary>
    public string PlaceByHand(string account, BrokerStopOrderRequest order)
    {
        lock (_gate)
        {
            var stop = new StopOrder(account, $"s{++_numbers}", order, _time.GetUtcNow());
            _stops.Add(stop);
            return stop.Id;
        }
    }

    /// <summary>
    ///     Forgets the orders, as the broker forgets the orders of a past day (design.md, decision 16).
    /// </summary>
    public void ForgetOrders()
    {
        lock (_gate)
        {
            foreach (Order order in _orders.Values)
            {
                order.Forgotten = true;
            }
        }
    }

    public Task<BrokerOrderState?> OrderStateAsync(ExchangeCredentials credentials, Guid requestId, decimal lot, CancellationToken cancellationToken)
    {
        Call(nameof(OrderStateAsync));
        lock (_gate)
        {
            if (!_orders.TryGetValue(requestId, out Order? order) || order.Forgotten)
            {
                return Task.FromResult<BrokerOrderState?>(null);
            }

            if (order.NotFound > 0)
            {
                order.NotFound--;
                return Task.FromResult<BrokerOrderState?>(null);
            }

            IReadOnlyList<ExchangeFill> fills = order.Fills(lot);
            if (StageLots is { } shown)
            {
                fills = [.. fills.Take((int)shown).Select(fill => fill with { Quantity = Math.Min(fill.Quantity, shown * lot) })];
            }

            return Task.FromResult<BrokerOrderState?>(new BrokerOrderState(order.Update(_time.GetUtcNow()), fills, order.Commission ?? 0m, false));
        }
    }

    public Task<IReadOnlyList<BrokerStopOrder>> StopOrdersAsync(ExchangeCredentials credentials, bool executed, CancellationToken cancellationToken)
    {
        Call(nameof(StopOrdersAsync));
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<BrokerStopOrder>>([.. _stops.Where(stop => stop.Account == credentials.BrokerAccount && stop.State == (executed ? BrokerStopState.Executed : BrokerStopState.Active)).Select(Told)]);
        }
    }

    public Task<ExchangeAnswer> PostStopOrderAsync(ExchangeCredentials credentials, BrokerStopOrderRequest order, CancellationToken cancellationToken)
    {
        Call(nameof(PostStopOrderAsync));
        lock (_gate)
        {
            if (StopAnswers.Count > 0)
            {
                return Task.FromResult(StopAnswers.Dequeue());
            }

            // The key of the request: a repeat of a stop order the broker holds is told as a duplicate.
            // A repeat is 30057 and nothing more, as the adapter tells it: which stop order the broker took is not told.
            if (_stops.Any(found => found.Request.RequestId == order.RequestId))
            {
                return Task.FromResult(new ExchangeAnswer(ExchangeAnswerKind.Temporary, ShareBrokerCodes.Duplicate, "запрос с таким ключом уже был (код 30057)"));
            }

            var stop = new StopOrder(credentials.BrokerAccount!, $"s{++_numbers}", order, _time.GetUtcNow());
            _stops.Add(stop);
            CountStopLosses(stop);
            if (LostStopAnswers > 0)
            {
                LostStopAnswers--;
                return Task.FromResult(new ExchangeAnswer(ExchangeAnswerKind.Temporary, ShareBrokerCodes.Unknown, "нет ответа"));
            }

            return Task.FromResult(new ExchangeAnswer(ExchangeAnswerKind.Accepted, null, null, stop.Id));
        }
    }

    public Task<ExchangeAnswer> CancelStopOrderAsync(ExchangeCredentials credentials, string stopOrderId, CancellationToken cancellationToken)
    {
        Call(nameof(CancelStopOrderAsync));
        lock (_gate)
        {
            if (SilentCancels > 0)
            {
                SilentCancels--;
                return Task.FromResult(new ExchangeAnswer(ExchangeAnswerKind.Temporary, ShareBrokerCodes.Unknown, "нет ответа"));
            }

            if (_stops.FirstOrDefault(stop => stop.Id == stopOrderId) is not { State: BrokerStopState.Active } found)
            {
                return Task.FromResult(new ExchangeAnswer(ExchangeAnswerKind.Unchanged));
            }

            found.State = BrokerStopState.Cancelled;
            return Task.FromResult(ExchangeAnswer.Accepted);
        }
    }

    /// <summary>
    ///     Takes a stop order away as the owner does in the application of the broker.
    /// </summary>
    public void CancelByHand(string stopOrderId)
    {
        lock (_gate)
        {
            _stops.Single(stop => stop.Id == stopOrderId).State = BrokerStopState.Cancelled;
        }
    }

    /// <summary>
    ///     The price reached a stop order: it places a market order at <paramref name="price" /> for its lots — whether shares
    ///     are there or not, as the broker may — and the stream tells the fill of that exchange order.
    /// </summary>
    public void Trigger(string stopOrderId, decimal price, bool stream = true)
    {
        var messages = new List<ExchangeMessage>();
        lock (_gate)
        {
            StopOrder stop = _stops.Single(found => found.Id == stopOrderId);
            stop.State = BrokerStopState.Executed;
            stop.ExchangeOrderId = $"o{++_numbers}";
            decimal lot = Lots.GetValueOrDefault(stop.Request.Uid, 10m);
            decimal quantity = stop.Request.Lots * lot;
            (string, string) key = (stop.Account, stop.Request.Uid);
            Holdings[key] = Holdings.GetValueOrDefault(key) + quantity * (int)stop.Request.Side;
            string trade = $"t{++_numbers}";
            DateTimeOffset now = _time.GetUtcNow();
            Operations.Add((stop.Account, new BrokerOperation($"op{++_numbers}", stop.Request.Uid, stop.Request.Side == TradeSide.Long ? BrokerOperationKind.Buy : BrokerOperationKind.Sell, price, quantity, quantity * price * -(int)stop.Request.Side, null, now, stop.ExchangeOrderId, [trade])));
            if (stream)
            {
                messages.Add(new ExchangeFill($"ti:{stop.ExchangeOrderId}:{trade}", stop.Request.Uid, null, stop.Request.Side, price, quantity, 0m, ExchangeFillType.Trade, ExchangeStopType.None, now));
                messages.Add(Position(stop.Request.Uid, Holdings[key]));
            }
        }

        Push(messages);
    }

    /// <summary>
    ///     The owner sells or buys shares in the application of the broker.
    /// </summary>
    public void Trade(string account, string uid, TradeSide side, decimal shares, decimal price, string? kind = null)
    {
        var messages = new List<ExchangeMessage>();
        lock (_gate)
        {
            (string, string) key = (account, uid);
            Holdings[key] = Holdings.GetValueOrDefault(key) + shares * (int)side;
            string order = $"o{++_numbers}";
            string trade = $"t{++_numbers}";
            DateTimeOffset now = _time.GetUtcNow();
            ExchangeFillType type = kind == "margin" ? ExchangeFillType.MarginCall : ExchangeFillType.Trade;
            messages.Add(new ExchangeFill($"ti:{order}:{trade}", uid, null, side, price, shares, 0m, type, ExchangeStopType.None, now));
            messages.Add(Position(uid, Holdings[key]));
        }

        Push(messages);
    }

    /// <summary>
    ///     Tells the streams of the accounts messages as the broker would.
    /// </summary>
    public void Tell(params ExchangeMessage[] messages)
    {
        Push(messages);
    }

    /// <summary>
    ///     An operation of the account: a buy, a sell, a charge for the carry.
    /// </summary>
    public void Operation(string account, BrokerOperation operation)
    {
        lock (_gate)
        {
            Operations.Add((account, operation));
        }
    }

    public Task<IReadOnlyList<BrokerOperation>> OperationsAsync(ExchangeCredentials credentials, string? uid, DateTimeOffset from, CancellationToken cancellationToken)
    {
        Call(nameof(OperationsAsync));
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<BrokerOperation>>([.. Operations.Where(item => item.Account == credentials.BrokerAccount && (uid is null || item.Operation.Uid == uid) && item.Operation.Time >= from).Select(item => item.Operation)]);
        }
    }

    public Task<decimal?> FeeRateAsync(ExchangeCredentials credentials, string uid, decimal price, decimal lot, CancellationToken cancellationToken)
    {
        Call(nameof(FeeRateAsync));
        return Task.FromResult(FeeRate);
    }

    /// <summary>
    ///     The rate the broker names for the probe of the fee; null for none.
    /// </summary>
    public decimal? FeeRate { get; set; } = 0.0005m;

    public Task<IExchangeSubscription> OpenAsync(Func<CancellationToken, Task<ExchangeCredentials?>> credentials, Action<ExchangeMessage> onMessage, Action<ExchangeStreamState> onState, CancellationToken cancellationToken)
    {
        Call("OpenStream");
        var subscriber = new Subscriber(this, onMessage, onState);
        lock (_gate)
        {
            _subscribers.Add(subscriber);
        }

        return Task.FromResult<IExchangeSubscription>(subscriber);
    }

    public Task<IExchangeSubscription> OpenAsync(Func<CancellationToken, Task<ExchangeCredentials?>> credentials, IReadOnlyCollection<string> uids, Action<ExchangeTicker> onTicker, Action<ExchangeStreamState> onState, CancellationToken cancellationToken)
    {
        Call("OpenPrices");
        var subscriber = new PriceSubscriber(this, uids, onTicker, onState);
        lock (_gate)
        {
            _priceSubscribers.Add(subscriber);
        }

        return Task.FromResult<IExchangeSubscription>(subscriber);
    }

    /// <summary>
    ///     The last price of a share on the stream of the prices.
    /// </summary>
    public void Tick(string uid, decimal last)
    {
        PriceSubscriber[] subscribers;
        lock (_gate)
        {
            Prices[uid] = last;
            subscribers = [.. _priceSubscribers.Where(subscriber => subscriber.Uids.Contains(uid))];
        }

        foreach (PriceSubscriber subscriber in subscribers)
        {
            subscriber.OnTicker(new ExchangeTicker(uid, null, last));
        }
    }

    /// <summary>
    ///     Tells the streams of the accounts a state: lost, back, closed.
    /// </summary>
    public void Stream(ExchangeStreamState state)
    {
        Subscriber[] subscribers;
        lock (_gate)
        {
            subscribers = [.. _subscribers];
        }

        foreach (Subscriber subscriber in subscribers)
        {
            subscriber.OnState(state);
        }
    }

    public int CallsOf(string call)
    {
        lock (_gate)
        {
            return Calls.Count(found => found == call);
        }
    }

    // A stop order as the broker tells it, with its date as the clock of the broker has it.
    private BrokerStopOrder Told(StopOrder stop)
    {
        BrokerStopOrder told = stop.Told();
        return told with { CreatedAt = StopDatesMissing ? DateTimeOffset.MinValue : told.CreatedAt + StopClockSkew };
    }

    private List<ExchangeMessage> Fill(Order order, decimal price, long lots)
    {
        BrokerOrder request = order.Request;
        decimal quantity = lots * order.Lot;
        (string, string) key = (order.Account, request.Uid);
        Holdings[key] = Holdings.GetValueOrDefault(key) + quantity * (int)request.Side;
        string trade = $"t{++_numbers}";
        DateTimeOffset now = _time.GetUtcNow();
        order.Trades.Add((trade, price, lots, now));
        order.Commission ??= CommissionAtOnce;
        if (!Streams)
        {
            return [];
        }

        List<ExchangeMessage> messages =
        [
            order.Update(now),
            new ExchangeFill($"ti:{order.OrderId}:{trade}", request.Uid, request.RequestId.ToString(), request.Side, price, quantity, 0m, ExchangeFillType.Trade, ExchangeStopType.None, now),
            Position(request.Uid, Holdings[key])
        ];
        if (order.Commission is { } fee and > 0)
        {
            messages.Add(new ExchangeFeeUpdate(request.Uid, request.RequestId.ToString(), fee));
        }

        return messages;
    }

    private static ExchangePosition Position(string uid, decimal shares)
    {
        return shares == 0
            ? ExchangePosition.Empty(uid)
            : new ExchangePosition(uid, shares > 0 ? TradeSide.Long : TradeSide.Short, Math.Abs(shares), null, null, null, null, true, null, null);
    }

    private void Push(IReadOnlyList<ExchangeMessage> messages)
    {
        if (messages.Count == 0)
        {
            return;
        }

        Subscriber[] subscribers;
        lock (_gate)
        {
            subscribers = [.. _subscribers];
        }

        foreach (Subscriber subscriber in subscribers)
        {
            foreach (ExchangeMessage message in messages)
            {
                subscriber.OnMessage(message);
            }
        }
    }

    private void Call(string name)
    {
        lock (_gate)
        {
            Calls.Add(name);
        }

        if (Fault(name) is { } exception)
        {
            throw exception;
        }
    }

    /// <summary>
    ///     A pause of the limiter for <paramref name="minutes" />, as <see cref="Fault" /> gives it.
    /// </summary>
    public ExchangePausedException Paused(double minutes)
    {
        return new ExchangePausedException(_time.GetUtcNow().AddMinutes(minutes), "Orders");
    }

    private sealed class Order(string account, BrokerOrder request, string orderId, decimal lot, int notFound)
    {
        public string Account { get; } = account;

        public BrokerOrder Request { get; } = request;

        public string OrderId { get; } = orderId;

        public decimal Lot { get; } = lot;

        public int NotFound { get; set; } = notFound;

        public decimal? Commission { get; set; }

        public bool Forgotten { get; set; }

        public bool Ended { get; set; }

        public List<(string Trade, decimal Price, long Lots, DateTimeOffset Time)> Trades { get; } = [];

        public ExchangeOrderUpdate Update(DateTimeOffset now)
        {
            long filled = Trades.Sum(trade => trade.Lots);
            ExchangeOrderState state = filled >= Request.Lots ? ExchangeOrderState.Filled
                : Ended ? ExchangeOrderState.Cancelled
                : filled > 0 ? ExchangeOrderState.PartiallyFilled : ExchangeOrderState.New;
            return new ExchangeOrderUpdate(Request.Uid, Request.RequestId.ToString(), OrderId, state, filled * Lot, null);
        }

        public IReadOnlyList<ExchangeFill> Fills(decimal lot)
        {
            return [.. Trades.Select(trade => new ExchangeFill($"ti:{OrderId}:{trade.Trade}", Request.Uid, Request.RequestId.ToString(), Request.Side, trade.Price, trade.Lots * lot, 0m, ExchangeFillType.Trade, ExchangeStopType.None, trade.Time))];
        }
    }

    // Under the gate: the stop-losses of the share of the account active now, the new one with them.
    private void CountStopLosses(StopOrder placed)
    {
        if (placed.Request.Kind != BrokerStopKind.StopLoss)
        {
            return;
        }

        int active = _stops.Count(stop => stop.State == BrokerStopState.Active && stop.Account == placed.Account && stop.Request.Uid == placed.Request.Uid && stop.Request.Kind == BrokerStopKind.StopLoss);
        MostStopLosses = Math.Max(MostStopLosses, active);
    }

    private sealed class StopOrder(string account, string id, BrokerStopOrderRequest request, DateTimeOffset created)
    {
        public string Account { get; } = account;

        public string Id { get; } = id;

        public BrokerStopOrderRequest Request { get; } = request;

        public BrokerStopState State { get; set; } = BrokerStopState.Active;

        public string? ExchangeOrderId { get; set; }

        public BrokerStopOrder Told()
        {
            return new BrokerStopOrder(Id, Request.Uid, Request.Kind, Request.Side, Request.Lots, Request.StopPrice, State, ExchangeOrderId, created);
        }
    }

    private sealed class Subscriber(MemoryBroker broker, Action<ExchangeMessage> onMessage, Action<ExchangeStreamState> onState) : IExchangeSubscription
    {
        public Action<ExchangeMessage> OnMessage { get; } = onMessage;

        public Action<ExchangeStreamState> OnState { get; } = onState;

        public ValueTask DisposeAsync()
        {
            lock (broker._gate)
            {
                broker._subscribers.Remove(this);
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class PriceSubscriber(MemoryBroker broker, IReadOnlyCollection<string> uids, Action<ExchangeTicker> onTicker, Action<ExchangeStreamState> onState) : IExchangeSubscription
    {
        public IReadOnlyCollection<string> Uids { get; } = uids;

        public Action<ExchangeTicker> OnTicker { get; } = onTicker;

        public Action<ExchangeStreamState> OnState { get; } = onState;

        public ValueTask DisposeAsync()
        {
            lock (broker._gate)
            {
                broker._priceSubscribers.Remove(this);
            }

            return ValueTask.CompletedTask;
        }
    }
}
