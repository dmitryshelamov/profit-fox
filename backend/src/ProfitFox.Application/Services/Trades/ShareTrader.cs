using System.Threading.Channels;

using Microsoft.Extensions.Logging;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Ports.Security;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Exceptions;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Application.Services.Trades;

/// <summary>
///     The loop of the trades on the shares at T-Invest while the trading Worker holds its lease (change take-moex-idea-trades,
///     design.md, decisions 3–8, 11, 14–16 and 21). It goes beside <see cref="Trader" />, which leads the trades of Bybit, so a
///     broker that does not answer never holds them. What it shares with Bybit: the trade with its states, the rows of the
///     orders written before the send, <see cref="TradeEventHandler" /> for the three kinds of messages, the repositories, the
///     emergency stop and the lease. What is of the broker lives here: the main session, the lots, the two stop orders the
///     guard places after the entry, «not known» rather than «no», the fee that comes after the fills, and the charge for the
///     carry of a short. Without trades on the shares it calls neither the broker nor the calendar.
/// </summary>
public sealed class ShareTrader(
    ITradeRepository trades,
    ITradeHaltRepository halt,
    ITradeSettingsRepository settings,
    IExchangeAccountRepository accounts,
    IShareBroker broker,
    IShareBrokerStream streams,
    ISharePriceStream prices,
    ITradingCalendarProvider calendars,
    ISecretProtector protector,
    TradingSettings options,
    TInvestTrading switches,
    TimeProvider time,
    ILogger<ShareTrader> logger)
{
    /// <summary>
    ///     How many reads of an order in a row must answer «not found» before an entry that may have gone is given up
    ///     (design.md, decision 16).
    /// </summary>
    public const int NotFoundReads = 5;

    /// <summary>
    ///     How many trading days a fee of the broker is waited for before its estimate is marked as not confirmed (decision 8).
    /// </summary>
    public const int FeeDays = 3;

    private static readonly TimeSpan NotFoundPause = TimeSpan.FromSeconds(1);

    // How far the clock of the broker may be from that of the bench for the time a stop order was placed (fourth round of the
    // review, finding 2: a minute, not five seconds; a stop order told without its date is not filtered by time at all).
    private static readonly TimeSpan TriedSkew = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan StatusPause = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan UnknownDayPause = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan[] FeeReads = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60)];

    private readonly Channel<Signal> _inbox = Channel.CreateUnbounded<Signal>(new UnboundedChannelOptions { SingleReader = true });
    private readonly TradeEventHandler _handler = new TradeEventHandler(trades, time, logger);
    private readonly Dictionary<Guid, Feed> _feeds = [];
    private readonly Dictionary<string, decimal> _lasts = new Dictionary<string, decimal>(StringComparer.Ordinal);
    private readonly Dictionary<Guid, (int Reads, DateTimeOffset Next)> _notFound = [];
    private readonly Dictionary<Guid, DateTimeOffset> _unfilled = [];
    private readonly Dictionary<(Guid Trade, int Number), int> _repeats = [];
    private readonly Dictionary<Guid, (DateTimeOffset Next, BrokerOrderState? State)> _entryReads = [];
    private readonly Dictionary<string, DateTimeOffset> _feeRead = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
    private readonly Dictionary<Guid, (Guid Account, DateTimeOffset Opened)> _shorts = [];
    private SubscriptionBox? _priceBox;
    private HashSet<string> _priceUids = new HashSet<string>(StringComparer.Ordinal);
    private bool _pricesLive;
    private DateTimeOffset _pricesPolled = DateTimeOffset.MinValue;
    private DateTimeOffset _feesChecked = DateTimeOffset.MinValue;
    private DateTimeOffset _marked = DateTimeOffset.MinValue;
    private DateOnly? _carryDay;
    private string _worker = "";

    /// <summary>
    ///     The Worker whose lease the writes go under; set by <see cref="RunAsync" />, or by a caller of
    ///     <see cref="PassAsync" />.
    /// </summary>
    public string Worker
    {
        get => _worker;
        init => _worker = value;
    }

    /// <summary>
    ///     Leads the trades on the shares until <paramref name="cancellationToken" /> is cancelled or the lease is lost.
    /// </summary>
    /// <exception cref="LeaseLostException">A write found the lease of another Worker.</exception>
    public async Task RunAsync(string worker, CancellationToken cancellationToken)
    {
        _worker = worker;
        logger.LogInformation("Worker {Worker} leads the trades on the shares.", worker);
        try
        {
            DateTimeOffset next = time.GetUtcNow();
            while (!cancellationToken.IsCancellationRequested)
            {
                TimeSpan wait = next - time.GetUtcNow();
                if (wait > TimeSpan.Zero && !_inbox.Reader.TryPeek(out _))
                {
                    using var timeout = new CancellationTokenSource(wait, time);
                    using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
                    try
                    {
                        await _inbox.Reader.WaitToReadAsync(both.Token);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        // The tick is due.
                    }
                }

                await TakeAllAsync(cancellationToken);
                if (time.GetUtcNow() >= next)
                {
                    await Guard(() => PassAsync(cancellationToken), cancellationToken);
                    next = time.GetUtcNow() + options.Tick;
                }
            }
        }
        finally
        {
            await CloseAllAsync();
            logger.LogInformation("Worker {Worker} no longer leads the trades on the shares.", worker);
        }
    }

    /// <summary>
    ///     The messages of the streams taken so far, in their order.
    /// </summary>
    public async Task TakeAllAsync(CancellationToken cancellationToken)
    {
        while (_inbox.Reader.TryRead(out Signal? signal))
        {
            await Guard(() => TakeAsync(signal, cancellationToken), cancellationToken);
        }
    }

    /// <summary>
    ///     One pass of the loop: the streams and the reads of the accounts, every trade, the prices, the loss of the day, the
    ///     stop orders of the closed trades, the fees and the charges for the carry. Each part on its own: a failure of one
    ///     does not stop the others.
    /// </summary>
    public async Task PassAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        IReadOnlyList<TradeBook> holding = await trades.HoldingAsync(MarketExchange.TInvest, cancellationToken);
        IReadOnlyList<TradeBook> unsettled = await trades.UnsettledAsync(MarketExchange.TInvest, cancellationToken);
        bool fees = now - _feesChecked >= options.PollInterval;
        IReadOnlyList<TradeBook> estimated = fees ? await trades.EstimatedAsync(MarketExchange.TInvest, cancellationToken) : [];
        if (fees)
        {
            _feesChecked = now;
        }

        if (holding.Count == 0 && unsettled.Count == 0 && estimated.Count == 0 && _feeds.Count == 0 && _shorts.Count == 0)
        {
            await ClosePricesAsync();
            return;
        }

        TradingCalendar calendar = await calendars.Get(MarketExchange.TInvest, cancellationToken);
        await Guard(() => FeedsAsync(holding, now, cancellationToken), cancellationToken);
        holding = await trades.HoldingAsync(MarketExchange.TInvest, cancellationToken);
        TradeHalt ban = await halt.GetAsync(MarketExchange.TInvest, cancellationToken);
        TradeSettings risk = await settings.GetAsync(MarketExchange.TInvest, cancellationToken);
        foreach (TradeBook book in holding)
        {
            if (book.Trade.AccountId is { } account && _feeds.TryGetValue(account, out Feed? feed))
            {
                await Guard(() => LeadAsync(book, feed, ban, risk, calendar, now, cancellationToken), cancellationToken);
            }
        }

        holding = await trades.HoldingAsync(MarketExchange.TInvest, cancellationToken);
        await Guard(() => PricesAsync(holding, calendar, now, cancellationToken), cancellationToken);
        await Guard(() => DayAsync(holding, calendar, now, cancellationToken), cancellationToken);
        await Guard(() => SettleAsync(unsettled, now, cancellationToken), cancellationToken);
        if (fees)
        {
            await Guard(() => FeesAsync(estimated, calendar, now, cancellationToken), cancellationToken);
        }

        await Guard(() => CarryAsync(holding, calendar, now, cancellationToken), cancellationToken);
    }

    // An error of a step is logged and the next goes on; a lost lease and the stop end the run.
    private async Task Guard(Func<Task> step, CancellationToken cancellationToken)
    {
        try
        {
            await step();
        }
        catch (Exception exception) when (exception is not LeaseLostException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "A step of the trading Worker of the shares failed.");
        }
    }

    // ------------------------------------------------------------------ the signals of the streams

    private async Task TakeAsync(Signal signal, CancellationToken cancellationToken)
    {
        switch (signal)
        {
            case Message message:
                if (_feeds.TryGetValue(message.AccountId, out Feed? feed) && feed.Box == message.Box)
                {
                    IReadOnlyList<TradeBook> holding = await trades.HoldingAsync(MarketExchange.TInvest, cancellationToken);
                    await HandleAsync(feed, message.Content, MessageSource.Stream, holding, cancellationToken);
                }

                break;
            case StreamChanged changed:
                if (_feeds.TryGetValue(changed.AccountId, out Feed? lost) && lost.Box == changed.Box)
                {
                    await StreamStateAsync(lost, changed.State, cancellationToken);
                }

                break;
            case Ticker ticker:
                if (ticker.Box == _priceBox && ticker.Prices.Last is { } last and > 0)
                {
                    _lasts[ticker.Prices.Symbol] = last;
                }

                break;
            case PricesChanged prices:
                if (prices.Box == _priceBox)
                {
                    _pricesLive = prices.State == ExchangeStreamState.Restored;
                }

                break;
        }
    }

    private async Task StreamStateAsync(Feed feed, ExchangeStreamState state, CancellationToken cancellationToken)
    {
        switch (state)
        {
            case ExchangeStreamState.Lost:
                // The broker breaks its streams every 10–30 minutes at night: a message, not an alarm (design.md, decision 11).
                logger.LogInformation("The stream of account {Account} at T-Invest broke: the account is polled.", feed.Account.Name);
                feed.StreamLive = false;
                await ModeAsync(feed, "poll", cancellationToken);
                feed.Polled = DateTimeOffset.MinValue;
                break;
            case ExchangeStreamState.Restored:
                logger.LogInformation("The stream of account {Account} at T-Invest is back: the account is read once.", feed.Account.Name);
                feed.StreamLive = true;
                await SyncAsync(feed, cancellationToken);
                break;
            case ExchangeStreamState.Closed:
                logger.LogWarning("The stream of account {Account} at T-Invest is closed: the account is polled.", feed.Account.Name);
                feed.StreamLive = false;
                await DropStreamAsync(feed);
                await ModeAsync(feed, "poll", cancellationToken);
                feed.Polled = DateTimeOffset.MinValue;
                break;
        }
    }

    // ------------------------------------------------------------------ the accounts

    private async Task FeedsAsync(IReadOnlyList<TradeBook> holding, DateTimeOffset now, CancellationToken cancellationToken)
    {
        HashSet<Guid> wanted = [.. holding.Select(book => book.Trade.AccountId).OfType<Guid>()];
        foreach (Guid id in wanted.Where(id => !_feeds.ContainsKey(id)))
        {
            if (await CredentialsAsync(id, cancellationToken) is not ({ } account, { } credentials))
            {
                continue;
            }

            var feed = new Feed(account, credentials);
            _feeds[id] = feed;
            await Guard(() => OpenStreamAsync(feed, cancellationToken), cancellationToken);
        }

        foreach (Feed feed in _feeds.Values.ToList())
        {
            if (wanted.Contains(feed.Account.Id))
            {
                feed.IdleSince = null;
            }
            else
            {
                feed.IdleSince ??= now;
                if (now - feed.IdleSince >= options.StreamIdle)
                {
                    logger.LogInformation("Account {Account} has no trades on the shares: its stream closes.", feed.Account.Name);
                    await DropStreamAsync(feed);
                    _feeds.Remove(feed.Account.Id);
                    await accounts.SetFeedAsync(feed.Account.Id, null, now, _worker, cancellationToken);
                    continue;
                }
            }

            if (feed.Subscription is null && now >= feed.ReopenAt)
            {
                await Guard(() => OpenStreamAsync(feed, cancellationToken), cancellationToken);
            }

            bool due = feed.StreamLive ? now - feed.Reconciled >= options.ControlInterval : now - feed.Polled >= options.PollInterval;
            if (due || feed.GuardDue)
            {
                feed.Polled = now;
                await SyncAsync(feed, cancellationToken);
            }
        }
    }

    private async Task OpenStreamAsync(Feed feed, CancellationToken cancellationToken)
    {
        var box = new SubscriptionBox();
        Guid id = feed.Account.Id;
        try
        {
            box.Value = await streams.OpenAsync(
                token => CredentialsOfAsync(id, token),
                message => _inbox.Writer.TryWrite(new Message(id, box, message)),
                state => _inbox.Writer.TryWrite(new StreamChanged(id, box, state)),
                cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "The stream of account {Account} at T-Invest did not open: the account is polled.", feed.Account.Name);
            feed.StreamLive = false;
            feed.ReopenAt = time.GetUtcNow() + options.MaxBackoff;
            await ModeAsync(feed, "poll", cancellationToken);
            return;
        }

        feed.Box = box;
        feed.StreamLive = true;
        // The subscription goes before the read: a message between them is not lost, and its repeat is dropped.
        await SyncAsync(feed, cancellationToken);
    }

    /// <summary>
    ///     Reads the account and puts it on the stream when its stream lives, or on the poll. A read that fails leaves the
    ///     account on the poll; only a lost lease goes up.
    /// </summary>
    private async Task SyncAsync(Feed feed, CancellationToken cancellationToken)
    {
        try
        {
            await ReconcileAsync(feed, cancellationToken);
        }
        catch (Exception exception) when (exception is not LeaseLostException && !cancellationToken.IsCancellationRequested)
        {
            if (exception is ExchangePausedException paused)
            {
                feed.Polled = paused.RetryAt - options.PollInterval;
            }

            logger.LogWarning(exception, "T-Invest did not read account {Account}: it is polled.", feed.Account.Name);
            await ModeAsync(feed, "poll", cancellationToken);
            return;
        }

        feed.Reconciled = time.GetUtcNow();
        feed.GuardDue = false;
        await ModeAsync(feed, feed.StreamLive && feed.Subscription is not null ? "stream" : "poll", cancellationToken);
    }

    private async Task ModeAsync(Feed feed, string mode, CancellationToken cancellationToken)
    {
        if (feed.Mode == mode)
        {
            return;
        }

        feed.Mode = mode;
        await accounts.SetFeedAsync(feed.Account.Id, mode, time.GetUtcNow(), _worker, cancellationToken);
    }

    /// <summary>
    ///     Reads the account and gives what it read to the handler as the stream would (design.md, decision 11): the positions
    ///     of the trades that hold their share — an empty one when the broker has none —, the orders sent and not ended, and
    ///     the stop orders the guard checks.
    /// </summary>
    private async Task ReconcileAsync(Feed feed, CancellationToken cancellationToken)
    {
        IReadOnlyList<TradeBook> holding = await trades.HoldingAsync(MarketExchange.TInvest, cancellationToken);
        TradeBook[] mine = [.. holding.Where(book => book.Trade.AccountId == feed.Account.Id)];
        if (mine.Length == 0)
        {
            return;
        }

        // The stop orders before the positions (second round of the review, finding 5): a stop that fills between the two
        // reads shows as an empty position, never as a stop gone from a position still there.
        feed.Active = await broker.StopOrdersAsync(feed.Credentials, false, cancellationToken);
        feed.Executed = null;
        IReadOnlyList<ExchangePosition> positions = await broker.PositionsAsync(feed.Credentials, cancellationToken);
        foreach (TradeBook book in mine.Where(book => book.Trade.State is TradeState.Open or TradeState.Closing))
        {
            ExchangePosition position = positions.FirstOrDefault(found => found.Symbol == book.Trade.InstrumentUid) ?? ExchangePosition.Empty(book.Trade.InstrumentUid!);
            await HandleAsync(feed, position, MessageSource.Rest, holding, cancellationToken);
        }

        foreach (TradeBook book in mine)
        {
            foreach (TradeOrder order in book.Orders.Where(order => order is { Purpose: TradeOrderPurpose.Entry or TradeOrderPurpose.Close, Status: TradeOrderStatus.Sent, RequestId: not null }))
            {
                await ReadOrderAsync(feed, book, order, holding, cancellationToken);
            }
        }

        // A stop order placed while its answer was lost is taken by its row (second round of the review, finding 1).
        foreach (TradeBook book in mine)
        {
            foreach (TradeOrder row in book.Orders.Where(order => order is { Purpose: TradeOrderPurpose.Stop or TradeOrderPurpose.Target, Status: TradeOrderStatus.Pending, Attempts: > 0 }))
            {
                if (await UnclaimedAsync(book, row, feed.Active, cancellationToken) is { } there)
                {
                    await AdoptAsync(book.Trade.Id, row, there.StopOrderId, cancellationToken);
                }
            }
        }

        // A stop order of a trade gone from the active ones while the position is empty: it filled, and the stream did not
        // tell (spec idea-trades «Поток брокера оборвался»). The fills come from the operations now, not after CloseWait.
        foreach (TradeBook book in mine.Where(book => book.Trade.State is TradeState.Open or TradeState.Closing))
        {
            bool gone = book.Orders.Any(order => order is { Purpose: TradeOrderPurpose.Stop or TradeOrderPurpose.Target, Status: TradeOrderStatus.Sent, ExchangeOrderId: { } id } && feed.Active.All(active => active.StopOrderId != id));
            if (gone && !positions.Any(position => position.Symbol == book.Trade.InstrumentUid && position.Size > 0) && await Book(book.Trade.Id, cancellationToken) is { Trade.FlatSince: not null } flat)
            {
                await FlatAsync(flat, feed, time.GetUtcNow(), cancellationToken, force: true);
            }
        }
    }

    // The state of an order of the bench by the key of its request; false when the broker answered «not found».
    private async Task<bool> ReadOrderAsync(Feed feed, TradeBook book, TradeOrder order, IReadOnlyList<TradeBook> holding, CancellationToken cancellationToken)
    {
        return await ReadStateAsync(feed, book, order, holding, cancellationToken) is not null;
    }

    // The state of an order of the bench given to the handler; null when the broker answered «not found».
    private async Task<BrokerOrderState?> ReadStateAsync(Feed feed, TradeBook book, TradeOrder order, IReadOnlyList<TradeBook> holding, CancellationToken cancellationToken)
    {
        if (await broker.OrderStateAsync(feed.Credentials, order.RequestId!.Value, book.Trade.Lot, cancellationToken) is not { } state)
        {
            return null;
        }

        foreach (ExchangeFill fill in state.Fills)
        {
            await HandleAsync(feed, state.MarginCall ? fill with { Type = ExchangeFillType.MarginCall } : fill, MessageSource.Rest, holding, cancellationToken);
        }

        // Told filled while its stages hold less (second round of the review, finding 4): the order stays sent and is read
        // again, so it is never left filled without its fills.
        ExchangeOrderUpdate update = state.Update.State == ExchangeOrderState.Filled && state.Fills.Sum(fill => fill.Quantity) < state.Update.Filled
            ? state.Update with { State = ExchangeOrderState.PartiallyFilled }
            : state.Update;
        await HandleAsync(feed, update, MessageSource.Rest, holding, cancellationToken);
        if (state.Commission > 0)
        {
            await HandleAsync(feed, new ExchangeFeeUpdate(book.Trade.InstrumentUid!, order.RequestId.Value.ToString(), state.Commission), MessageSource.Rest, holding, cancellationToken);
        }

        return state;
    }

    // ------------------------------------------------------------------ the messages

    /// <summary>
    ///     A message of the broker for the handler (design.md, decision 21): the share by its ticker, the key of the request
    ///     by the number of the order of the bench, a fill of an exchange order a stop order of the trade placed with the kind
    ///     of that stop order, the fee of a fill of a share estimated by the rate of the trade until the broker tells it.
    /// </summary>
    private async Task HandleAsync(Feed feed, ExchangeMessage message, MessageSource source, IReadOnlyList<TradeBook> holding, CancellationToken cancellationToken)
    {
        TradeBook[] mine = [.. holding.Where(book => book.Trade.AccountId == feed.Account.Id)];
        switch (message)
        {
            case ExchangeFeeUpdate fee:
                // The fee may come after the close: the trades no longer held are looked at among those still estimated.
                (TradeBook? owner, TradeOrder? feeOrder) = Order(mine, fee.OrderLinkId);
                if (owner is null)
                {
                    (owner, feeOrder) = Order((await trades.EstimatedAsync(MarketExchange.TInvest, cancellationToken)).Where(book => book.Trade.AccountId == feed.Account.Id), fee.OrderLinkId);
                }

                if (owner is not null && feeOrder is { ExchangeOrderId: { } exchangeId })
                {
                    await TellFeeAsync(owner.Trade.Id, exchangeId, fee.Fee, fee.Confirmed, cancellationToken);
                }

                return;
            case ExchangeOrderUpdate update:
                if (Order(mine, update.OrderLinkId) is ({ } book, { } order))
                {
                    await _handler.HandleAsync(_worker, feed.Account.Id, update with { Symbol = book.Trade.Symbol, OrderLinkId = order.LinkId }, source, holding, cancellationToken);
                }

                return;
            case ExchangeFill fill:
                await FillAsync(feed, fill, source, mine, holding, cancellationToken);
                return;
            case ExchangePosition position:
                if (mine.FirstOrDefault(book => book.Trade.InstrumentUid == position.Symbol) is { } held)
                {
                    await _handler.HandleAsync(_worker, feed.Account.Id, position with { Symbol = held.Trade.Symbol }, source, holding, cancellationToken);
                    if (position.Size > 0 && held.Trade.State == TradeState.Open)
                    {
                        feed.GuardDue |= source == MessageSource.Stream;
                    }
                }

                return;
        }
    }

    private async Task FillAsync(Feed feed, ExchangeFill fill, MessageSource source, TradeBook[] mine, IReadOnlyList<TradeBook> holding, CancellationToken cancellationToken)
    {
        (TradeBook? book, TradeOrder? order) = Order(mine, fill.OrderLinkId);
        book ??= mine.FirstOrDefault(found => found.Trade.InstrumentUid == fill.Symbol);
        if (book is null)
        {
            return;
        }

        Trade trade = book.Trade;
        ExchangeStopType stop = fill.StopType;
        TradeOrder? stopRow = null;
        if (order is null && OrderOf(fill.ExecId) is { } exchangeOrder)
        {
            // An exchange order of the broker: one a stop order of the trade placed closes «по стопу» or «по цели»
            // (design.md, decision 7).
            feed.Executed ??= await broker.StopOrdersAsync(feed.Credentials, true, cancellationToken);
            if (feed.Executed.FirstOrDefault(executed => executed.ExchangeOrderId == exchangeOrder) is { } executedStop
                && book.Orders.FirstOrDefault(row => row.Purpose is TradeOrderPurpose.Stop or TradeOrderPurpose.Target && row.ExchangeOrderId == executedStop.StopOrderId) is { } row)
            {
                stop = row.Purpose == TradeOrderPurpose.Stop ? ExchangeStopType.StopLoss : ExchangeStopType.TakeProfit;
                stopRow = row;
            }
        }

        // The fills of one order never hold more than it (design.md, decision 1): one told by both sources with another
        // trade id is not written twice.
        decimal cap = order?.Quantity ?? trade.Quantity;
        decimal before = book.Fills.Count > 0 ? book.Fills.Where(kept => SameOrder(kept.ExecId, fill.ExecId)).Sum(kept => kept.Quantity) : await OrderFilledAsync(trade.Id, fill.ExecId, cancellationToken);
        bool beyond = order?.Purpose == TradeOrderPurpose.Entry && trade.Numbers.Entered + fill.Quantity > trade.Quantity;
        if ((before + fill.Quantity > cap || beyond) && !Known(book, fill.ExecId))
        {
            logger.LogWarning("Trade {Trade} on {Symbol}: the fill {Exec} of {Quantity} would take the order past {Cap}; it is not written.", trade.Id, trade.Symbol, fill.ExecId, fill.Quantity, cap);
            return;
        }

        decimal fee = fill.Fee;
        FillFeeState state = fill.FeeState;
        if (fill.Type != ExchangeFillType.Funding && fee == 0m && trade.FeeRate is { } rate)
        {
            fee = decimal.Round(fill.Price * fill.Quantity * rate, 2);
            state = FillFeeState.Estimated;
        }

        ExchangeFill told = fill with { Symbol = trade.Symbol, OrderLinkId = order?.LinkId, StopType = stop, Fee = fee, FeeState = state };
        await _handler.HandleAsync(_worker, feed.Account.Id, told, source, holding, cancellationToken);
        if (stopRow is not null)
        {
            await trades.ChangeAsync(trade.Id, _worker, changed =>
            {
                if (changed.Orders.FirstOrDefault(row => row.Number == stopRow.Number) is not { } current || !current.CanMoveTo(TradeOrderStatus.Filled))
                {
                    return false;
                }

                changed.Put(current with { Status = TradeOrderStatus.Filled });
                return true;
            }, null, cancellationToken);
        }

        if (order?.Purpose == TradeOrderPurpose.Entry)
        {
            feed.GuardDue = true;
        }
    }

    private async Task<decimal> OrderFilledAsync(Guid tradeId, string execId, CancellationToken cancellationToken)
    {
        return (await trades.FillsAsync(tradeId, cancellationToken)).Where(kept => SameOrder(kept.ExecId, execId)).Sum(kept => kept.Quantity);
    }

    private static bool Known(TradeBook book, string execId)
    {
        return book.Fills.Any(kept => kept.ExecId == execId);
    }

    // The number of the order of the broker in the key of a fill of the adapter, «ti:{order}:{trade}»; null for another key.
    private static string? OrderOf(string execId)
    {
        string[] parts = execId.Split(':');
        return parts.Length == 3 && parts[0] == "ti" && parts[1] != "op" && parts[1] != "carry" ? parts[1] : null;
    }

    private static bool SameOrder(string kept, string execId)
    {
        return OrderOf(execId) is { } order && OrderOf(kept) == order;
    }

    // The trade and its order by the key of the request the broker tells: the text of its Guid.
    private static (TradeBook? Book, TradeOrder? Order) Order(IEnumerable<TradeBook> books, string? requestId)
    {
        if (!Guid.TryParse(requestId, out Guid key))
        {
            return (null, null);
        }

        foreach (TradeBook book in books)
        {
            if (book.Orders.FirstOrDefault(order => order.RequestId == key) is { } order)
            {
                return (book, order);
            }
        }

        return (null, null);
    }

    // ------------------------------------------------------------------ a trade

    private async Task LeadAsync(TradeBook book, Feed feed, TradeHalt ban, TradeSettings risk, TradingCalendar calendar, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        if (trade.Side == TradeSide.Short && trade.State is TradeState.Open or TradeState.Closing && trade.OpenedAt is { } opened)
        {
            _shorts[trade.Id] = (feed.Account.Id, opened);
        }

        switch (trade.State)
        {
            case TradeState.Pending:
                await EntryAsync(book, feed, ban, calendar, risk, now, cancellationToken);
                break;
            case TradeState.Open:
                TradeCloseReason? close = ban.Halted ? TradeCloseReason.Halt : Due(trade, calendar, now) ? TradeCloseReason.Time : null;
                // A close the broker refused is tried again after a pause that grows; meanwhile the trade has its stop orders
                // back (second round of the review, finding 2).
                TradeOrder? lastClose = book.Orders.Where(order => order.Purpose == TradeOrderPurpose.Close).MaxBy(order => order.Number);
                int refusals = book.Orders.Count(order => order is { Purpose: TradeOrderPurpose.Close, Status: TradeOrderStatus.Rejected });
                bool resting = lastClose is { Status: TradeOrderStatus.Rejected } && now < lastClose.CreatedAt + Backoff(refusals);
                await UnfinishedEntryAsync(book, feed, now, cancellationToken);
                if (close is { } reason && !resting)
                {
                    // The end is decided on the book read before the pass: under the lock it is checked again, so an end moved
                    // by «Сохранить срок» in between is not closed by the end (review of change edit-share-trade-stop-and-end,
                    // round 1), as the close by the end of Bybit checks its end again.
                    TradeBook? closing = await trades.ChangeAsync(trade.Id, _worker,
                        changed => (reason != TradeCloseReason.Time || Due(changed.Trade, calendar, now)) && TradeEventHandler.AddClose(changed, reason, now), null, cancellationToken);
                    if (closing?.Trade.State == TradeState.Closing && closing.Orders.FirstOrDefault(order => order is { Purpose: TradeOrderPurpose.Close, Status: TradeOrderStatus.Pending }) is { } written)
                    {
                        logger.LogInformation("Trade {Trade} on {Symbol} closes: {Reason}.", trade.Id, trade.Symbol, reason);
                        // At once: outside the session the close is put off to the open on this pass already.
                        await CloseAsync(closing, written, feed, calendar, now, cancellationToken);
                    }
                }
                else if (await GuardAsync(book, feed, now, cancellationToken) is { } passed
                         && passed.Orders.FirstOrDefault(order => order is { Purpose: TradeOrderPurpose.Close, Status: TradeOrderStatus.Pending }) is { } byStop)
                {
                    // The new stop of the trade the price has passed (change edit-share-trade-stop-and-end, design.md, decision
                    // 3): the close goes at once as any other, its stop-loss stays until the close cancels it.
                    logger.LogInformation("Trade {Trade} on {Symbol} closes: the price passed its new stop {Stop}.", trade.Id, trade.Symbol, trade.Stop);
                    await CloseAsync(passed, byStop, feed, calendar, now, cancellationToken);
                }

                await FlatAsync(book, feed, now, cancellationToken);
                break;
            case TradeState.Closing:
                if (book.Orders.FirstOrDefault(order => order is { Purpose: TradeOrderPurpose.Close, Status: TradeOrderStatus.Pending }) is { } pending)
                {
                    if (pending.NextAttemptAt <= now)
                    {
                        await CloseAsync(book, pending, feed, calendar, now, cancellationToken);
                    }

                    TradeBook? after = await Book(trade.Id, cancellationToken);
                    if (after is { Trade.State: TradeState.Closing } && after.Orders.Any(order => order is { Purpose: TradeOrderPurpose.Close, Status: TradeOrderStatus.Pending }))
                    {
                        // The close waits: the stop of the trade stays at the broker, or is placed back after a close put off
                        // once its stop orders were cancelled (design.md, decision 6).
                        await GuardAsync(after, feed, now, cancellationToken);
                    }
                }
                else if (trade.Numbers.Held > 0 && !book.Orders.Any(order => order is { Purpose: TradeOrderPurpose.Close, Status: TradeOrderStatus.Sent }))
                {
                    await trades.ChangeAsync(trade.Id, _worker, changed => TradeEventHandler.AddRest(changed, now), null, cancellationToken);
                }

                await FlatAsync(book, feed, now, cancellationToken);
                break;
        }
    }

    private async Task<TradeBook?> Book(Guid id, CancellationToken cancellationToken)
    {
        return await trades.ChangeAsync(id, _worker, _ => false, null, cancellationToken);
    }

    /// <summary>
    ///     Whether the end of a trade on a share came (design.md, decision 3): the main session traded for the duration of the
    ///     trade — its own once the owner moved it, else that of its idea (change edit-share-trade-stop-and-end, design.md,
    ///     decision 4) — after the moment of the idea. A trade without the duration ends by its written end.
    /// </summary>
    public static bool Due(Trade trade, TradingCalendar calendar, DateTimeOffset now)
    {
        return trade.TradingDuration is { } after ? calendar.Elapsed(trade.IdeaMoment!.Value, now) >= after : trade.Until <= now;
    }

    /// <summary>
    ///     The length of the main session of the trading day of <paramref name="now" />, or of the next trading day when that
    ///     day has none (change edit-share-trade-stop-and-end, design.md, decision 4: «+1 д»); null when the calendar does not
    ///     know a day on the way.
    /// </summary>
    public static TimeSpan? SessionLength(TradingCalendar calendar, DateTimeOffset now)
    {
        if (calendar.AlwaysOpen)
        {
            return null;
        }

        for (DateOnly day = TradingCalendar.DayOf(now); calendar.Knows(day); day = day.AddDays(1))
        {
            if (calendar.SessionOf(day) is { } session)
            {
                return session.End - session.Start;
            }
        }

        return null;
    }

    /// <summary>
    ///     Whether the continuous trading of the main session goes at <paramref name="now" /> by the calendar of the bench, and
    ///     when it opens next; the next open is null when a day on the way is not known (design.md, decision 3).
    /// </summary>
    public static (bool Open, DateTimeOffset? Next) Session(TradingCalendar calendar, DateTimeOffset now)
    {
        DateOnly day = TradingCalendar.DayOf(now);
        if (calendar.SessionOf(day) is { } session && session.Start <= now && now < session.End)
        {
            return (true, null);
        }

        return (false, calendar.NextOpen(now));
    }

    // ------------------------------------------------------------------ the entry

    private async Task EntryAsync(TradeBook book, Feed feed, TradeHalt ban, TradingCalendar calendar, TradeSettings risk, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        if (book.Orders.FirstOrDefault(order => order.Number == 1) is not { } entry)
        {
            return;
        }

        bool late = now - trade.CreatedAt >= trade.EntryWait;
        if (entry.Status == TradeOrderStatus.Pending)
        {
            string? reason = ban.Halted ? "стоп-кран" : late ? "вход не ушёл вовремя" : null;
            if (reason is null && entry.NextAttemptAt > now)
            {
                return;
            }

            try
            {
                reason ??= await RefusalAsync(trade, calendar, risk, feed, now, cancellationToken);
            }
            catch (ExchangePausedException paused)
            {
                // The checks of the price are not skipped: the entry waits for the read (second round, finding 7).
                await DeferAsync(trade.Id, entry.Number, paused.RetryAt, null, cancellationToken);
                return;
            }

            if (reason is not null)
            {
                await GiveUpAsync(book, entry, feed, reason, now, cancellationToken);
                return;
            }

            ShareTradingStatus status;
            try
            {
                status = await broker.TradingStatusAsync(feed.Credentials, trade.InstrumentUid!, cancellationToken);
            }
            catch (ExchangePausedException paused)
            {
                await DeferAsync(trade.Id, entry.Number, paused.RetryAt, null, cancellationToken);
                return;
            }

            if (!status.Open)
            {
                // The word of the broker: the first minute of a session, a discrete auction. The entry is tried again until
                // its wait ends.
                await DeferAsync(trade.Id, entry.Number, now + StatusPause, "акция сейчас не торгуется по рынку", cancellationToken);
                return;
            }

            await SendAsync(book, entry, feed, trade.Side, trade.Side == TradeSide.Short, now, cancellationToken);
            return;
        }

        await UnfinishedEntryAsync(book, feed, now, cancellationToken);
    }

    /// <summary>
    ///     An entry taken — or told filled — whose fills hold less than it, past its wait (second round of the review, finding
    ///     4; third round, findings B and D). Its order is read no more often than the poll — the control read once the trade
    ///     is open —; an order the exchange ended with its stages adding up is final and its short quantity is the trade's;
    ///     past CloseWait the trade opens, or is completed, by what the order executed and the account holds, never by more.
    ///     The time of the next read is set before the read, so a read that fails in any way waits its turn (fourth round of the
    ///     review, finding 5); a token the broker does not take names the account as elsewhere, and the rest of the pass —
    ///     the close at the end, the stop — goes on.
    /// </summary>
    private async Task UnfinishedEntryAsync(TradeBook book, Feed feed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        if (book.Orders.FirstOrDefault(order => order.Number == 1) is not { Status: TradeOrderStatus.Sent or TradeOrderStatus.Filled } entry
            || now - trade.CreatedAt < trade.EntryWait || trade.Numbers.Entered >= entry.Quantity || trade.State is not (TradeState.Pending or TradeState.Open))
        {
            _unfilled.Remove(trade.Id);
            _entryReads.Remove(trade.Id);
            return;
        }

        DateTimeOffset since = _unfilled.TryGetValue(trade.Id, out DateTimeOffset seen) ? seen : _unfilled[trade.Id] = now;
        (DateTimeOffset next, BrokerOrderState? state) = _entryReads.GetValueOrDefault(trade.Id);
        try
        {
            if (entry.RequestId is not null && next <= now)
            {
                DateTimeOffset after = now + (trade.State == TradeState.Pending ? options.PollInterval : options.ControlInterval);
                _entryReads[trade.Id] = (after, state);
                IReadOnlyList<TradeBook> holding = await trades.HoldingAsync(MarketExchange.TInvest, cancellationToken);
                state = await ReadStateAsync(feed, book, entry, holding, cancellationToken) ?? state;
                _entryReads[trade.Id] = (after, state);
                if (state is not null && await FinalAsync(trade.Id, state, cancellationToken))
                {
                    return;
                }
            }

            if (now - since < options.CloseWait)
            {
                return;
            }

            decimal? executed = state?.Update.Filled;
            if (trade.State == TradeState.Pending)
            {
                await SnapshotAsync(trade, feed, now, cancellationToken, executed);
            }
            else if (executed is { } done)
            {
                await CompleteAsync(trade, feed, now, done, cancellationToken);
            }
        }
        catch (ExchangeKeyRejectedException)
        {
            await RejectedKeyAsync(trade.Id, entry.Number, feed, now, cancellationToken);
        }
        catch (ExchangeException exception)
        {
            logger.LogWarning("T-Invest did not tell the entry of trade {Trade} now: {Reason}. It is read again later.", trade.Id, exception.Message);
        }
    }

    /// <summary>
    ///     An entry the exchange ended — filled, cancelled or rejected — with the stages adding up to what it executed is final
    ///     (third round of the review, finding B): the quantity of its order becomes what it executed, so it is not read again,
    ///     and the trade is as large as what it executed — its quantity and its amount (fourth round of the review, finding 4).
    /// </summary>
    private async Task<bool> FinalAsync(Guid tradeId, BrokerOrderState state, CancellationToken cancellationToken)
    {
        decimal staged = state.Fills.Sum(fill => fill.Quantity);
        if (state.Update.State is not (ExchangeOrderState.Filled or ExchangeOrderState.Cancelled or ExchangeOrderState.Rejected) || staged != state.Update.Filled || staged <= 0)
        {
            return false;
        }

        TradeBook? ended = await trades.ChangeAsync(tradeId, _worker, changed =>
        {
            if (changed.Orders.FirstOrDefault(order => order.Number == 1) is not { } current || changed.Trade.Numbers.Entered != staged || current.Quantity == staged)
            {
                return false;
            }

            changed.Put(current with { Status = TradeOrderStatus.Filled, Quantity = staged, Refusal = $"исполнена частично: {TradeTexts.Price(staged)} акций" });
            if (staged < changed.Trade.Quantity)
            {
                changed.Trade.EndEntryAt(staged);
            }

            return true;
        }, null, cancellationToken);
        if (ended is null || ended.Orders.Single(order => order.Number == 1).Quantity != staged)
        {
            return false;
        }

        logger.LogInformation("Trade {Trade}: the exchange ended its entry with {Shares} shares; the trade holds them.", tradeId, staged);
        _entryReads.Remove(tradeId);
        return true;
    }

    // The part of the entry its order executed and the fills do not hold yet, at the mean price of the fills — never more than
    // the order executed, so shares the owner bought on the account are not the trade's (third round, finding D).
    private async Task CompleteAsync(Trade trade, Feed feed, DateTimeOffset now, decimal executed, CancellationToken cancellationToken)
    {
        if (Math.Min(executed, trade.Quantity) - trade.Numbers.Entered <= 0)
        {
            return;
        }

        IReadOnlyList<ExchangePosition> positions = await broker.PositionsAsync(feed.Credentials, cancellationToken);
        if (positions.FirstOrDefault(position => position.Symbol == trade.InstrumentUid && position.Size > 0 && position.Side == trade.Side) is not { } held)
        {
            return;
        }

        TradeBook? completed = await trades.ChangeAsync(trade.Id, _worker, changed =>
        {
            decimal missing = Math.Min(Math.Min(executed, held.Size), changed.Trade.Quantity) - changed.Trade.Numbers.Entered;
            if (changed.Trade.State != TradeState.Open || missing <= 0)
            {
                return false;
            }

            decimal price = changed.Trade.Numbers.EntryPrice ?? changed.Trade.ClickPrice;
            decimal fee = trade.FeeRate is { } rate ? decimal.Round(price * missing * rate, 2) : 0m;
            changed.Fills.Add(new TradeFill($"ti:position:{trade.Id:N}:{changed.Trade.Numbers.Entered}", trade.Id, trade.Side, price, missing, fee, FillKind.Entry, null, now, FillFeeState.Estimated));
            changed.Trade.Apply(changed.Fills);
            TradeOrder entry = changed.Orders.Single(order => order.Number == 1);
            changed.Put(entry with { Status = TradeOrderStatus.Filled, Quantity = Math.Min(entry.Quantity, changed.Trade.Numbers.Entered) });
            return true;
        }, null, cancellationToken);
        if (completed is not null)
        {
            logger.LogWarning("Trade {Trade} on {Symbol}: its entry is completed by what its order executed ({Entered} shares); its fills did not come within {Wait}.", trade.Id, trade.Symbol, completed.Trade.Numbers.Entered, options.CloseWait);
            feed.GuardDue = true;
        }
    }

    /// <summary>
    ///     Why an entry of a share about to be sent no longer goes: the switches of the server, the main session closed by the
    ///     calendar, less trading time left than the margin, the price of the broker past the stop or the target, or gone from
    ///     the price of the click by more than the drift. Null when it goes.
    /// </summary>
    private async Task<string?> RefusalAsync(Trade trade, TradingCalendar calendar, TradeSettings risk, Feed feed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!switches.Enabled)
        {
            return "торговля по акциям выключена на сервере";
        }

        if (trade.Side == TradeSide.Short && !switches.ShortsOn)
        {
            return "шорты по акциям выключены на сервере";
        }

        if (!Session(calendar, now).Open)
        {
            return "основная сессия закрыта";
        }

        if (trade.IdeaAfter is { } after && after - calendar.Elapsed(trade.IdeaMoment!.Value, now) < risk.ExpiryMargin)
        {
            return "до срока идеи меньше запаса";
        }

        decimal? price = await broker.LastPriceAsync(feed.Credentials, trade.InstrumentUid!, cancellationToken);
        if (price is not { } known || known <= 0)
        {
            return "цена акции неизвестна";
        }

        int sign = (int)trade.Side;
        if ((known - trade.Stop) * sign <= 0)
        {
            return $"цена {TradeTexts.Price(known)} прошла стоп сделки {TradeTexts.Price(trade.Stop)}";
        }

        if (trade.Target is { } target && (known - target) * sign >= 0)
        {
            return $"цена {TradeTexts.Price(known)} прошла цель сделки {TradeTexts.Price(target)}";
        }

        decimal drift = (known - trade.ClickPrice) * sign / trade.ClickPrice;
        return drift > options.EntryDrift
            ? $"цена {TradeTexts.Price(known)} ушла от цены клика {TradeTexts.Price(trade.ClickPrice)} в сторону сделки на {TradeTexts.Price(decimal.Round(drift * 100, 2))} % — больше допуска {TradeTexts.Price(options.EntryDrift * 100)} %"
            : null;
    }

    /// <summary>
    ///     Gives an entry up with the reason (design.md, decision 16). An entry that was tried may be at the broker though its
    ///     answer was lost: it is read by the key of its request, and only five «not found» a second apart with no shares of
    ///     the trade on the account give it up; a position there opens the trade by it.
    /// </summary>
    private async Task GiveUpAsync(TradeBook book, TradeOrder entry, Feed feed, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        if (entry.Attempts > 0 && entry.RequestId is not null)
        {
            (int reads, DateTimeOffset next) = _notFound.GetValueOrDefault(trade.Id);
            if (next > now)
            {
                return;
            }

            IReadOnlyList<TradeBook> holding = await trades.HoldingAsync(MarketExchange.TInvest, cancellationToken);
            try
            {
                if (await ReadOrderAsync(feed, book, entry, holding, cancellationToken))
                {
                    logger.LogWarning("The entry {Order} of trade {Trade} was at T-Invest after all ({Reason} not applied): the trade is led on.", entry.LinkId, trade.Id, reason);
                    _notFound.Remove(trade.Id);
                    await trades.ChangeAsync(trade.Id, _worker, changed =>
                    {
                        if (changed.Orders.Single(order => order.Number == 1) is not { Status: TradeOrderStatus.Pending } current)
                        {
                            return false;
                        }

                        changed.Put(current with { Status = TradeOrderStatus.Sent });
                        return true;
                    }, null, cancellationToken);
                    return;
                }

                if (await SnapshotAsync(trade, feed, now, cancellationToken))
                {
                    _notFound.Remove(trade.Id);
                    return;
                }
            }
            catch (ExchangeException exception) when (exception is not ExchangeKeyRejectedException)
            {
                // Not known: read again on a later pass; nothing is given up on a read that did not answer.
                logger.LogWarning(exception, "T-Invest did not answer about the entry {Order} of trade {Trade}: it is read again.", entry.LinkId, trade.Id);
                _notFound[trade.Id] = (reads, now + NotFoundPause);
                return;
            }

            if (reads + 1 < NotFoundReads)
            {
                _notFound[trade.Id] = (reads + 1, now + NotFoundPause);
                return;
            }

            _notFound.Remove(trade.Id);
        }

        await trades.ChangeAsync(trade.Id, _worker, changed =>
        {
            if (changed.Trade.State != TradeState.Pending)
            {
                return false;
            }

            changed.Put(changed.Orders.Single(order => order.Number == 1) with { Status = TradeOrderStatus.Cancelled });
            changed.Trade.Cancel(reason is "вход не ушёл вовремя" or "стоп-кран" or "основная сессия закрыта" ? reason : $"вход отменён: {reason}", now);
            return true;
        }, null, cancellationToken);
        logger.LogWarning("Trade {Trade} on {Symbol} is cancelled: {Reason}.", trade.Id, trade.Symbol, reason);
    }

    // A position of the share on the account of the side of the trade opens a trade still without fills by it (design.md,
    // decision 16: the position of the account decides, not the answer about the order). True when it opened.
    private async Task<bool> SnapshotAsync(Trade trade, Feed feed, DateTimeOffset now, CancellationToken cancellationToken, decimal? executed = null)
    {
        IReadOnlyList<ExchangePosition> positions = await broker.PositionsAsync(feed.Credentials, cancellationToken);
        if (positions.FirstOrDefault(position => position.Symbol == trade.InstrumentUid && position.Size > 0 && position.Side == trade.Side) is not { } held)
        {
            return false;
        }

        decimal price = held.AveragePrice ?? trade.ClickPrice;
        // What the order executed, when the broker told it: shares the owner holds besides are not the trade's (third round,
        // finding D); otherwise the position decides (design.md, decision 16).
        decimal size = Math.Min(Math.Min(held.Size, trade.Quantity), executed is > 0 ? executed.Value : decimal.MaxValue);
        if (executed is 0m)
        {
            return false;
        }

        TradeBook? opened = await trades.ChangeAsync(trade.Id, _worker, changed =>
        {
            if (changed.Trade.State != TradeState.Pending || changed.Trade.Numbers.Entered > 0)
            {
                return false;
            }

            decimal fee = trade.FeeRate is { } rate ? decimal.Round(price * size * rate, 2) : 0m;
            changed.Fills.Add(new TradeFill(TradeResult.SnapshotId(trade.Id), trade.Id, trade.Side, price, size, fee, FillKind.Entry, null, now, FillFeeState.Estimated));
            changed.Trade.Apply(changed.Fills);
            changed.Put(changed.Orders.Single(order => order.Number == 1) with { Status = TradeOrderStatus.Filled });
            return true;
        }, null, cancellationToken);
        if (opened?.Trade.State == TradeState.Open)
        {
            logger.LogWarning("Trade {Trade} on {Symbol} opens by the position of the account ({Size} shares): its order is not known to T-Invest.", trade.Id, trade.Symbol, size);
            feed.GuardDue = true;
            return true;
        }

        return false;
    }

    // ------------------------------------------------------------------ the orders

    /// <summary>
    ///     Sends a market order of a trade written before: the attempt and the key of the request are written first, so a
    ///     repeat carries the same key (design.md, decisions 2 and 14).
    /// </summary>
    private async Task SendAsync(TradeBook book, TradeOrder order, Feed feed, TradeSide side, bool confirmMargin, DateTimeOffset now, CancellationToken cancellationToken, decimal? size = null)
    {
        Trade trade = book.Trade;
        Guid request = order.RequestId ?? Guid.NewGuid();
        int attempts = order.Attempts + 1;
        decimal quantity = size ?? (order.Purpose == TradeOrderPurpose.Close && trade.Numbers.Held > 0 ? trade.Numbers.Held : order.Quantity);
        await trades.ChangeAsync(trade.Id, _worker, changed =>
        {
            changed.Put(changed.Orders.Single(found => found.Number == order.Number) with { Attempts = attempts, NextAttemptAt = now + Backoff(attempts), RequestId = request });
            return true;
        }, null, cancellationToken);
        long lots = (long)decimal.Floor(quantity / trade.Lot);
        logger.LogInformation("Trade {Trade}: the {Purpose} {Order} goes to T-Invest, {Side} {Lots} lots of {Symbol}.", trade.Id, order.Purpose, order.LinkId, side, lots, trade.Symbol);
        ExchangeAnswer answer;
        try
        {
            answer = await broker.PostOrderAsync(feed.Credentials, new BrokerOrder(trade.InstrumentUid!, side, lots, request, confirmMargin), cancellationToken);
        }
        catch (ExchangePausedException paused)
        {
            await DeferAsync(trade.Id, order.Number, paused.RetryAt, null, cancellationToken);
            return;
        }
        catch (ExchangeKeyRejectedException)
        {
            await RejectedKeyAsync(trade.Id, order.Number, feed, now, cancellationToken);
            return;
        }

        await AnsweredAsync(trade, order.Number, answer, now, cancellationToken);
        if (answer.Kind == ExchangeAnswerKind.Duplicate)
        {
            // Taken before, its answer lost: its state is read now rather than by the next read of the account.
            IReadOnlyList<TradeBook> holding = await trades.HoldingAsync(MarketExchange.TInvest, cancellationToken);
            if (holding.FirstOrDefault(found => found.Trade.Id == trade.Id) is { } current && current.Orders.FirstOrDefault(found => found.Number == order.Number) is { } sent)
            {
                await ReadOrderAsync(feed, current, sent, holding, cancellationToken);
            }
        }
    }

    // An answer of the table of design.md, decision 14: an outcome not known is no decision and goes again with the same key.
    private async Task AnsweredAsync(Trade trade, int number, ExchangeAnswer answer, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await trades.ChangeAsync(trade.Id, _worker, book =>
        {
            if (book.Orders.FirstOrDefault(found => found.Number == number) is not { } current)
            {
                return false;
            }

            switch (answer.Kind)
            {
                case ExchangeAnswerKind.Accepted or ExchangeAnswerKind.Duplicate when current.Status == TradeOrderStatus.Pending:
                    book.Put(current with { Status = TradeOrderStatus.Sent, ExchangeOrderId = answer.OrderId ?? current.ExchangeOrderId, Refusal = null });
                    if (book.Trade.Reason is { } told && told.StartsWith(KeyRefused, StringComparison.Ordinal))
                    {
                        book.Trade.Reason = null;
                    }

                    return true;
                case ExchangeAnswerKind.Temporary or ExchangeAnswerKind.Unchanged:
                    book.Put(current with { NextAttemptAt = now + Backoff(current.Attempts), Refusal = Refusal(answer) });
                    logger.LogWarning("T-Invest did not take {Order} of trade {Trade} for now ({Attempts}): {Code}", current.LinkId, trade.Id, current.Attempts, answer.Code);
                    return true;
                case ExchangeAnswerKind.Refused:
                    string reason = $"Т-Инвест: {answer.Reason}";
                    book.Put(current with { Status = TradeOrderStatus.Rejected, Refusal = reason });
                    if (current.Purpose == TradeOrderPurpose.Entry && book.Trade.State == TradeState.Pending)
                    {
                        book.Trade.Cancel(answer.Reason ?? reason, now);
                    }
                    else if (current.Purpose == TradeOrderPurpose.Close && book.Trade.State == TradeState.Closing)
                    {
                        book.Trade.CloseRefused(reason);
                    }

                    logger.LogWarning("T-Invest refused {Order} of trade {Trade}: {Reason}", current.LinkId, trade.Id, reason);
                    return true;
                default:
                    return false;
            }
        }, null, cancellationToken);
    }

    private static string? Refusal(ExchangeAnswer answer)
    {
        return answer.Code switch
        {
            ShareBrokerCodes.Unknown => "исход заявки неизвестен: повтор с тем же ключом",
            ShareBrokerCodes.SessionClosed => "Т-Инвест: сессия закрыта (код 30098)",
            ShareBrokerCodes.OutOfBand => "Т-Инвест: цена вне разрешённого коридора (код 30099)",
            _ => answer.Reason
        };
    }

    private const string KeyRefused = "Т-Инвест не принимает токен аккаунта";

    // Why the stop orders of a trade were cancelled before its close: a close the broker refused gives them back.
    private const string CloseCancel = "снята перед закрытием по рынку";

    // A token the broker does not take: the order waits and the trade names the account (spec idea-trades «Токен отклонён при
    // отправке»); nothing is cancelled.
    private async Task RejectedKeyAsync(Guid tradeId, int number, Feed feed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await trades.ChangeAsync(tradeId, _worker, book =>
        {
            if (book.Orders.FirstOrDefault(found => found.Number == number) is not { } current)
            {
                return false;
            }

            book.Put(current with { NextAttemptAt = now + options.MaxBackoff, Refusal = $"{KeyRefused} «{feed.Account.Name}»" });
            book.Trade.Reason = $"{KeyRefused} «{feed.Account.Name}»";
            return true;
        }, null, cancellationToken);
        logger.LogWarning("T-Invest does not take the token of account {Account}: the orders of trade {Trade} wait.", feed.Account.Name, tradeId);
    }

    private async Task DeferAsync(Guid tradeId, int number, DateTimeOffset at, string? reason, CancellationToken cancellationToken)
    {
        await trades.ChangeAsync(tradeId, _worker, book =>
        {
            if (book.Orders.FirstOrDefault(found => found.Number == number) is not { Status: TradeOrderStatus.Pending } current)
            {
                return false;
            }

            book.Put(current with { NextAttemptAt = at, Refusal = reason ?? current.Refusal });
            return true;
        }, null, cancellationToken);
    }

    // ------------------------------------------------------------------ the close

    /// <summary>
    ///     The close of a trade on a share in the order of design.md, decision 6: the calendar says the trading goes, the broker
    ///     takes market orders of the share, the position is read again and is there, the stop orders of the trade are
    ///     cancelled, and only then the close goes. Outside the main session it waits for its open; a close the broker put off
    ///     after the stop orders were cancelled gets its stop back from the guard.
    /// </summary>
    private async Task CloseAsync(TradeBook book, TradeOrder close, Feed feed, TradingCalendar calendar, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        (bool open, DateTimeOffset? next) = Session(calendar, now);
        if (!open)
        {
            string wait = next is { } opens ? $"ждёт открытия основной сессии, {opens:O}" : "ждёт открытия основной сессии";
            await DeferAsync(trade.Id, close.Number, next ?? now + UnknownDayPause, wait, cancellationToken);
            return;
        }

        decimal size;
        try
        {
            if (!(await broker.TradingStatusAsync(feed.Credentials, trade.InstrumentUid!, cancellationToken)).Open)
            {
                await DeferAsync(trade.Id, close.Number, now + StatusPause, "Т-Инвест пока не принимает рыночные заявки по акции", cancellationToken);
                return;
            }

            IReadOnlyList<ExchangePosition> positions = await broker.PositionsAsync(feed.Credentials, cancellationToken);
            if (positions.FirstOrDefault(position => position.Symbol == trade.InstrumentUid && position.Size > 0 && position.Side == trade.Side) is not { } held)
            {
                // The position is gone — a stop order filled while the close waited: no close goes, the fills close the trade.
                await DeferAsync(trade.Id, close.Number, now + StatusPause, "позиции у брокера нет: закрытие не уходит", cancellationToken);
                await HandleAsync(feed, ExchangePosition.Empty(trade.InstrumentUid!), MessageSource.Rest, await trades.HoldingAsync(MarketExchange.TInvest, cancellationToken), cancellationToken);
                feed.Executed = null;
                return;
            }

            size = trade.Numbers.Held > 0 ? Math.Min(trade.Numbers.Held, held.Size) : held.Size;
            if (!await CancelStopsAsync(book, feed, CloseCancel, now, cancellationToken))
            {
                await DeferAsync(trade.Id, close.Number, now + StatusPause, "Т-Инвест не снял стоп-заявку сделки: закрытие повторится", cancellationToken);
                return;
            }
        }
        catch (ExchangePausedException paused)
        {
            await DeferAsync(trade.Id, close.Number, paused.RetryAt, "Т-Инвест ограничил запросы: закрытие уйдёт после паузы", cancellationToken);
            return;
        }
        catch (ExchangeKeyRejectedException)
        {
            await RejectedKeyAsync(trade.Id, close.Number, feed, now, cancellationToken);
            return;
        }

        TradeBook current = await Book(trade.Id, cancellationToken) ?? book;
        if (current.Orders.FirstOrDefault(order => order.Number == close.Number) is not { Status: TradeOrderStatus.Pending } pending)
        {
            return;
        }

        // What the broker holds, if less than the trade: a part bought back by hand or by a margin call whose fills are not
        // written yet is not bought again (second round of the review, finding 6).
        await SendAsync(current, pending, feed, trade.Side == TradeSide.Long ? TradeSide.Short : TradeSide.Long, false, now, cancellationToken, size);
    }

    /// <summary>
    ///     Cancels the stop orders of a trade not ended (design.md, decision 6): one never tried is given up in the base, one
    ///     sent or tried is cancelled at the broker first. Whether every one is ended.
    /// </summary>
    private async Task<bool> CancelStopsAsync(TradeBook book, Feed? feed, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        bool all = true;
        foreach (TradeOrder row in book.Orders.Where(order => order.Purpose is TradeOrderPurpose.Stop or TradeOrderPurpose.Target && order.Status is TradeOrderStatus.Pending or TradeOrderStatus.Sent).ToList())
        {
            string? refusal = reason;
            TradeOrderStatus ended = TradeOrderStatus.Cancelled;
            string? orderId = row.ExchangeOrderId;
            if (orderId is null && row.Attempts > 0 && feed is not null)
            {
                // Tried and not answered: the broker may hold it under no number of the row (second round, finding 1).
                orderId = (await UnclaimedAsync(book, row, await broker.StopOrdersAsync(feed.Credentials, false, cancellationToken), cancellationToken))?.StopOrderId;
            }

            if (orderId is { } id)
            {
                if (feed is null)
                {
                    refusal = "аккаунта нет: снимите стоп-заявку у брокера руками";
                }
                else
                {
                    ExchangeAnswer answer = await broker.CancelStopOrderAsync(feed.Credentials, id, cancellationToken);
                    // What the account holds changed: the guard reads it anew (third round, finding A).
                    feed.Active = null;
                    if (!answer.Taken)
                    {
                        all = false;
                        int attempts = row.Attempts + 1;
                        await trades.ChangeAsync(book.Trade.Id, _worker, changed =>
                        {
                            if (changed.Orders.FirstOrDefault(order => order.Number == row.Number) is not { Status: TradeOrderStatus.Pending or TradeOrderStatus.Sent } current)
                            {
                                return false;
                            }

                            changed.Put(current with { Attempts = attempts, NextAttemptAt = now + Backoff(attempts), Refusal = $"Т-Инвест не снял стоп-заявку: {answer.Reason ?? "нет ответа"}" });
                            return true;
                        }, null, cancellationToken);
                        logger.LogWarning("T-Invest did not cancel the stop order {Order} of trade {Trade}: {Reason}. It is tried again.", id, book.Trade.Id, answer.Reason);
                        continue;
                    }

                    if (answer.Kind == ExchangeAnswerKind.Unchanged)
                    {
                        // No longer active: cancelled by hand or executed; an executed one is a fill, not a cancel.
                        feed.Executed = await broker.StopOrdersAsync(feed.Credentials, true, cancellationToken);
                        if (feed.Executed.Any(executed => executed.StopOrderId == id))
                        {
                            ended = TradeOrderStatus.Filled;
                            refusal = book.Trade.Holds ? null : "исполнилась после закрытия сделки: на счёте позиция не из сделки";
                        }
                    }
                }
            }

            await trades.ChangeAsync(book.Trade.Id, _worker, changed =>
            {
                if (changed.Orders.FirstOrDefault(order => order.Number == row.Number) is not { } current || !current.CanMoveTo(ended))
                {
                    return false;
                }

                changed.Put(current with { Status = ended, Refusal = refusal });
                return true;
            }, null, cancellationToken);
        }

        return all;
    }

    // ------------------------------------------------------------------ the guard of the stop

    /// <summary>
    ///     The stop orders of a trade at the broker (design.md, decision 5; spec trade-risk «Стоп-заявка сделки стоит у
    ///     брокера»): once the entry ended the stop-loss and, once, the take-profit go for the whole quantity; a stop-loss not
    ///     there, whose price is not the stop of the trade — nearer or farther — or on another quantity is cancelled and, once
    ///     the broker answered, placed anew (change edit-share-trade-stop-and-end, design.md, decision 2); a take-profit taken
    ///     away by hand is not placed back. Only a refusal with the decision of the broker counts as an attempt. When the last
    ///     price of the share has passed a new stop of an open trade, the stop-loss stays and the close «по стопу» or «по
    ///     пределу потери» is written (decision 3): the book of the trade closing is given back, null otherwise.
    /// </summary>
    private async Task<TradeBook?> GuardAsync(TradeBook book, Feed feed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        // An empty position told by the broker: the stop may have filled; nothing is placed until the fills tell.
        // What is held is protected at once, also while the entry is not complete (second round of the review, finding 4).
        if (trade.Numbers.Held <= 0 || trade.FlatSince is not null || trade.State is not (TradeState.Open or TradeState.Closing))
        {
            return null;
        }

        IReadOnlyList<BrokerStopOrder> active;
        try
        {
            active = feed.Active ??= await broker.StopOrdersAsync(feed.Credentials, false, cancellationToken);
        }
        catch (ExchangePausedException)
        {
            return null;
        }

        long lots = (long)decimal.Floor(trade.Numbers.Held / trade.Lot);
        TradeSide exit = trade.Side == TradeSide.Long ? TradeSide.Short : TradeSide.Long;
        TradeOrder? stopRow = book.Orders.Where(order => order is { Purpose: TradeOrderPurpose.Stop, Status: TradeOrderStatus.Pending or TradeOrderStatus.Sent }).MaxBy(order => order.Number);
        BrokerStopOrder? standing = stopRow is { Status: TradeOrderStatus.Sent, ExchangeOrderId: { } placed }
            ? active.FirstOrDefault(order => order.StopOrderId == placed && order.Kind == BrokerStopKind.StopLoss)
            : null;
        // The stop of the trade lies on the step of the price and goes to the broker as it is: equal without a margin (decision 2).
        bool inPlace = standing is not null && standing.Lots == lots && standing.StopPrice == trade.Stop;
        if (standing is not null && standing.StopPrice != trade.Stop && await PassedAsync(trade, feed, cancellationToken))
        {
            // The price has passed the new stop (decision 3): the stop-loss there is not cancelled for it; an open trade closes
            // by the market, a closing one keeps the stop-loss until its close goes.
            if (trade.State != TradeState.Open)
            {
                return null;
            }

            TradeCloseReason reason = trade.StopSource == StopSource.Limit ? TradeCloseReason.LossLimit : TradeCloseReason.Stop;
            TradeBook? closing = await trades.ChangeAsync(trade.Id, _worker, changed => changed.Trade.Stop == trade.Stop && TradeEventHandler.AddClose(changed, reason, now), null, cancellationToken);
            return closing?.Trade.State == TradeState.Closing ? closing : null;
        }

        if (!inPlace && stopRow is { Status: TradeOrderStatus.Sent, ExchangeOrderId: { } gone } && active.All(order => order.StopOrderId != gone))
        {
            // Gone from the active ones: it may have filled after the position was read (second round, finding 5). A filled
            // stop is a fill to come, and nothing is placed on a position about to be empty.
            feed.Executed = await broker.StopOrdersAsync(feed.Credentials, true, cancellationToken);
            if (feed.Executed.Any(order => order.StopOrderId == gone))
            {
                await MarkAsync(trade.Id, stopRow.Number, TradeOrderStatus.Filled, null, cancellationToken);
                return null;
            }
        }

        if (!inPlace && await ReplaceAsync(book, stopRow, active, lots, "стоп-лосса у брокера нет, он не по цене стопа сделки или не на количество сделки", now, cancellationToken))
        {
            // A row tried for the same quantity is repeated; one for another quantity was ended by ReplaceAsync.
            TradeOrder? repeat = stopRow is { Status: TradeOrderStatus.Pending } && stopRow.Quantity == lots * trade.Lot ? stopRow : null;
            await PlaceStopAsync(book, repeat, TradeOrderPurpose.Stop, exit, lots, trade.Stop, feed, now, cancellationToken);
        }
        else if (inPlace && (trade.StopFailures > 0 || trade.StopRefusal is not null || trade.StopMoved))
        {
            // The stop of the trade stands at the broker: the window no longer says it is being set (decision 5).
            await trades.ChangeAsync(trade.Id, _worker, changed =>
            {
                changed.Trade.StopFailures = 0;
                changed.Trade.StopRefusal = null;
                if (changed.Trade.Stop == trade.Stop)
                {
                    changed.Trade.StopMoved = false;
                }

                return true;
            }, null, cancellationToken);
        }

        if (trade.Target is not { } target || trade.State != TradeState.Open)
        {
            return null;
        }

        TradeOrder? targetRow = book.Orders.Where(order => order.Purpose == TradeOrderPurpose.Target).MaxBy(order => order.Number);
        // A target the bench itself cancelled before a close the broker refused comes back (second round, finding 2).
        if (targetRow is null or { Status: TradeOrderStatus.Cancelled, Refusal: CloseCancel })
        {
            await PlaceStopAsync(book, null, TradeOrderPurpose.Target, exit, lots, target, feed, now, cancellationToken);
        }
        else if (targetRow is { Status: TradeOrderStatus.Pending } && targetRow.NextAttemptAt <= now)
        {
            await PlaceStopAsync(book, targetRow, TradeOrderPurpose.Target, exit, lots, target, feed, now, cancellationToken);
        }
        else if (targetRow is { Status: TradeOrderStatus.Sent, ExchangeOrderId: { } id })
        {
            BrokerStopOrder? there = active.FirstOrDefault(order => order.StopOrderId == id);
            if (there is null)
            {
                // Taken away by hand: the target is not placed back, as on Bybit.
                await MarkAsync(trade.Id, targetRow.Number, TradeOrderStatus.Cancelled, "снята не стендом: цель не ставится заново", cancellationToken);
            }
            else if (there.Lots != lots && await ReplaceAsync(book, targetRow, active, lots, "количество сделки изменилось", now, cancellationToken))
            {
                await PlaceStopAsync(book, null, TradeOrderPurpose.Target, exit, lots, target, feed, now, cancellationToken);
            }
        }

        return null;
    }

    /// <summary>
    ///     Whether the last price of the share has passed the stop of the trade (design.md, decision 3): the price of the stream
    ///     while it is live, else read at the broker. False when the price is not known — the stop-loss is then moved as usual.
    /// </summary>
    private async Task<bool> PassedAsync(Trade trade, Feed feed, CancellationToken cancellationToken)
    {
        decimal? price = _pricesLive && _lasts.TryGetValue(trade.InstrumentUid!, out decimal streamed) ? streamed : null;
        if (price is null)
        {
            try
            {
                price = await broker.LastPriceAsync(feed.Credentials, trade.InstrumentUid!, cancellationToken);
            }
            catch (ExchangeException)
            {
                return false;
            }
        }

        return price is { } last and > 0 && (last - trade.Stop) * (int)trade.Side <= 0;
    }

    // Takes a stop order of the trade that is not right away: cancelled at the broker when still there, ended in the base.
    // False while the broker did not cancel it.
    private async Task<bool> ReplaceAsync(TradeBook book, TradeOrder? row, IReadOnlyList<BrokerStopOrder> active, long lots, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (row is { Status: TradeOrderStatus.Pending, Attempts: > 0, ExchangeOrderId: null } && row.Quantity != lots * book.Trade.Lot)
        {
            // Tried for another quantity and not answered: one the broker holds is cancelled before a new key goes (second
            // round of the review, finding 1).
            if (await UnclaimedAsync(book, row, active, cancellationToken) is { } there)
            {
                if (!_feeds.TryGetValue(book.Trade.AccountId ?? Guid.Empty, out Feed? holder) || !(await broker.CancelStopOrderAsync(holder.Credentials, there.StopOrderId, cancellationToken)).Taken)
                {
                    return false;
                }

                holder.Active = null;
            }

            await MarkAsync(book.Trade.Id, row.Number, TradeOrderStatus.Cancelled, reason, cancellationToken);
            return true;
        }

        if (row is not { Status: TradeOrderStatus.Sent, ExchangeOrderId: { } id })
        {
            return row is null || row.NextAttemptAt <= now;
        }

        if (active.Any(order => order.StopOrderId == id))
        {
            if (!_feeds.TryGetValue(book.Trade.AccountId ?? Guid.Empty, out Feed? feed) || !(await broker.CancelStopOrderAsync(feed.Credentials, id, cancellationToken)).Taken)
            {
                return false;
            }

            feed.Active = null;
            logger.LogInformation("Trade {Trade}: the stop order {Order} is cancelled to be placed on {Lots} lots ({Reason}).", book.Trade.Id, id, lots, reason);
        }

        await MarkAsync(book.Trade.Id, row.Number, TradeOrderStatus.Cancelled, reason, cancellationToken);
        return true;
    }

    /// <summary>
    ///     A stop order of the share at the broker that a tried row of the trade stands for and no row holds yet: of its kind,
    ///     the side that closes the trade, its lots and its price (second round of the review, finding 1). With
    ///     <paramref name="window" /> it was placed while the row was tried, give or take <see cref="TriedSkew" />; a stop
    ///     order the broker tells without its date passes the window (fourth round of the review, finding 2).
    /// </summary>
    private async Task<BrokerStopOrder?> UnclaimedAsync(TradeBook book, TradeOrder row, IReadOnlyList<BrokerStopOrder> active, CancellationToken cancellationToken, bool window = true)
    {
        if (row is not { Price: { } price, Purpose: TradeOrderPurpose.Stop or TradeOrderPurpose.Target, Attempts: > 0 } || book.Trade.Lot <= 0
            || book.Trade is not { AccountId: { } account, InstrumentUid: { } uid })
        {
            return null;
        }

        BrokerStopKind kind = row.Purpose == TradeOrderPurpose.Stop ? BrokerStopKind.StopLoss : BrokerStopKind.TakeProfit;
        TradeSide exit = book.Trade.Side == TradeSide.Long ? TradeSide.Short : TradeSide.Long;
        long lots = (long)decimal.Floor(row.Quantity / book.Trade.Lot);
        BrokerStopOrder[] alike = [.. active.Where(order => order.Uid == uid && order.Kind == kind && order.Side == exit && order.Lots == lots && order.StopPrice == price)];
        if (alike.Length == 0)
        {
            return null;
        }

        // Held by no row of any trade of the account on the share, and placed while the row was tried — not a stop of another
        // trade, nor one the owner placed before (third round of the review, finding A).
        IReadOnlySet<string> claimed = await trades.StopOrderIdsAsync(account, uid, cancellationToken);
        DateTimeOffset first = row.CreatedAt - TriedSkew;
        DateTimeOffset last = row.NextAttemptAt - Backoff(row.Attempts) + TriedSkew;
        return alike
            .Where(order => !claimed.Contains(order.StopOrderId))
            .Where(order => !window || order.CreatedAt == DateTimeOffset.MinValue || order.CreatedAt >= first && order.CreatedAt <= last)
            .MinBy(order => order.CreatedAt);
    }

    // The row takes the stop order the broker holds for it.
    private async Task AdoptAsync(Guid tradeId, TradeOrder row, string stopOrderId, CancellationToken cancellationToken)
    {
        await trades.ChangeAsync(tradeId, _worker, changed =>
        {
            if (changed.Orders.FirstOrDefault(order => order.Number == row.Number) is not { Status: TradeOrderStatus.Pending } current)
            {
                return false;
            }

            changed.Put(current with { Status = TradeOrderStatus.Sent, ExchangeOrderId = stopOrderId, Refusal = null });
            if (current.Purpose == TradeOrderPurpose.Stop)
            {
                changed.Trade.StopFailures = 0;
                changed.Trade.StopRefusal = null;
            }

            return true;
        }, null, cancellationToken);
        logger.LogWarning("Trade {Trade}: the stop order {Order} whose answer was lost is at T-Invest; its row takes it.", tradeId, stopOrderId);
    }

    private async Task MarkAsync(Guid tradeId, int number, TradeOrderStatus status, string? refusal, CancellationToken cancellationToken)
    {
        await trades.ChangeAsync(tradeId, _worker, changed =>
        {
            if (changed.Orders.FirstOrDefault(order => order.Number == number) is not { } current || !current.CanMoveTo(status))
            {
                return false;
            }

            changed.Put(current with { Status = status, Refusal = refusal });
            return true;
        }, null, cancellationToken);
    }

    /// <summary>
    ///     Places a stop order of a trade: its row is written before the send with a new key, the answer is kept with it. A
    ///     stop-loss the broker refused with its decision counts as an attempt of the trade, and the last attempt closes it «без
    ///     стопа»; a take-profit refused stays refused; no answer goes again later and is not counted.
    /// </summary>
    private async Task PlaceStopAsync(TradeBook book, TradeOrder? pending, TradeOrderPurpose purpose, TradeSide side, long lots, decimal price, Feed feed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        if (lots <= 0 || pending is { } waiting && waiting.NextAttemptAt > now)
        {
            return;
        }

        var key = Guid.NewGuid();
        if (pending is { Attempts: > 0 })
        {
            // Tried and not answered (second round of the review, finding 1): one the broker placed is taken by the row; a
            // repeat of the same stop carries the same key, so the broker tells it a duplicate.
            IReadOnlyList<BrokerStopOrder> active;
            try
            {
                active = feed.Active ??= await broker.StopOrdersAsync(feed.Credentials, false, cancellationToken);
            }
            catch (ExchangePausedException paused)
            {
                await DeferAsync(trade.Id, pending.Number, paused.RetryAt, null, cancellationToken);
                return;
            }

            if (await UnclaimedAsync(book, pending, active, cancellationToken) is { } there)
            {
                await AdoptAsync(trade.Id, pending, there.StopOrderId, cancellationToken);
                return;
            }

            if (pending.RequestId is { } same && pending.Price == price && pending.Quantity == lots * trade.Lot)
            {
                key = same;
            }
        }

        int number = 0;
        TradeBook? written = await trades.ChangeAsync(trade.Id, _worker, changed =>
        {
            if (changed.Trade.State is not (TradeState.Open or TradeState.Closing))
            {
                return false;
            }

            number = pending?.Number ?? changed.NextNumber;
            int attempts = (pending?.Attempts ?? 0) + 1;
            changed.Put(new TradeOrder(
                trade.Id,
                number,
                purpose,
                purpose == TradeOrderPurpose.Stop ? TradeCloseReason.Stop : TradeCloseReason.Target,
                lots * trade.Lot,
                TradeOrderStatus.Pending,
                attempts,
                now + Backoff(attempts),
                null,
                null,
                pending?.CreatedAt ?? now,
                price,
                null,
                false,
                key));
            return true;
        }, null, cancellationToken);
        if (written is null || number == 0 || written.Trade.State is not (TradeState.Open or TradeState.Closing))
        {
            return;
        }

        BrokerStopKind kind = purpose == TradeOrderPurpose.Stop ? BrokerStopKind.StopLoss : BrokerStopKind.TakeProfit;
        // The sell of a long never consents to an uncovered position; the buy that closes a short needs no consent either.
        var request = new BrokerStopOrderRequest(trade.InstrumentUid!, kind, side, lots, price, key, false);
        ExchangeAnswer answer;
        try
        {
            answer = await broker.PostStopOrderAsync(feed.Credentials, request, cancellationToken);
        }
        catch (ExchangePausedException paused)
        {
            _repeats.Remove((trade.Id, number));
            await DeferAsync(trade.Id, number, paused.RetryAt, null, cancellationToken);
            return;
        }
        catch (ExchangeKeyRejectedException)
        {
            _repeats.Remove((trade.Id, number));
            await RejectedKeyAsync(trade.Id, number, feed, now, cancellationToken);
            return;
        }

        feed.Active = null;
        logger.LogInformation("Trade {Trade}: the {Kind} of {Lots} lots of {Symbol} at {Price} is {Answer}.", trade.Id, kind, lots, trade.Symbol, price, answer.Kind);
        bool giveUp = false;
        if (answer is { Kind: ExchangeAnswerKind.Temporary, Code: ShareBrokerCodes.Duplicate } && written.Orders.FirstOrDefault(order => order.Number == number) is { } tried)
        {
            (giveUp, string? there) = await RepeatAsync(written, tried, feed, cancellationToken);
            if (there is not null)
            {
                await AdoptAsync(trade.Id, tried, there, cancellationToken);
                return;
            }
        }
        else
        {
            _repeats.Remove((trade.Id, number));
        }

        await trades.ChangeAsync(trade.Id, _worker, changed =>
        {
            if (changed.Orders.FirstOrDefault(order => order.Number == number) is not { Status: TradeOrderStatus.Pending } current)
            {
                return false;
            }

            switch (answer.Kind)
            {
                case ExchangeAnswerKind.Accepted or ExchangeAnswerKind.Duplicate:
                    changed.Put(current with { Status = TradeOrderStatus.Sent, ExchangeOrderId = answer.OrderId, Refusal = null });
                    if (purpose == TradeOrderPurpose.Stop)
                    {
                        changed.Trade.StopFailures = 0;
                        changed.Trade.StopRefusal = null;
                        // The stop of the trade is at the broker: the window no longer says it is being set (change
                        // edit-share-trade-stop-and-end, design.md, decision 5).
                        if (changed.Trade.Stop == price)
                        {
                            changed.Trade.StopMoved = false;
                        }
                    }

                    return true;
                case ExchangeAnswerKind.Refused:
                    string reason = $"Т-Инвест: {answer.Reason}";
                    changed.Put(current with { Status = TradeOrderStatus.Rejected, Refusal = reason });
                    if (purpose == TradeOrderPurpose.Stop)
                    {
                        changed.Trade.StopFailures++;
                        changed.Trade.StopRefusal = reason;
                        logger.LogWarning("T-Invest did not take the stop of trade {Trade} ({Failures} of {Attempts}): {Reason}", trade.Id, changed.Trade.StopFailures, changed.Trade.StopAttempts, reason);
                        if (changed.Trade.StopFailures >= changed.Trade.StopAttempts)
                        {
                            TradeEventHandler.AddClose(changed, TradeCloseReason.NoStop, now);
                        }
                    }

                    return true;
                case ExchangeAnswerKind.Temporary when giveUp:
                    // The key was used, and the broker holds nothing by it after so many reads in a row: the order is not
                    // active, the try counts and the next row goes with a new key (third round of the review, finding C;
                    // fourth round, findings 1 and 6).
                    string gone = "Т-Инвест: заявка с этим ключом уже была, у брокера её нет (код 30057)";
                    changed.Put(current with { Status = TradeOrderStatus.Rejected, Refusal = gone });
                    if (purpose == TradeOrderPurpose.Stop)
                    {
                        changed.Trade.StopFailures++;
                        changed.Trade.StopRefusal = gone;
                        if (changed.Trade.StopFailures >= changed.Trade.StopAttempts)
                        {
                            TradeEventHandler.AddClose(changed, TradeCloseReason.NoStop, now);
                        }
                    }

                    return true;
                default:
                    changed.Put(current with { Refusal = Refusal(answer) });
                    return true;
            }
        }, null, cancellationToken);
    }

    /// <summary>
    ///     A repeat of the key of a stop order told 30057 (fourth round of the review, findings 1, 3 and 6): the stop orders of
    ///     the account are read anew. One the row stands for is taken by it; one alike that no row holds, even placed out of
    ///     the window of the row, keeps the key and is not counted. Only «read, and nothing found» counts, and only in a row:
    ///     a read that failed or any other answer starts the count anew. The key is given up at
    ///     <see cref="TInvestTrading.DuplicateLimit" /> such answers in a row.
    /// </summary>
    private async Task<(bool GiveUp, string? There)> RepeatAsync(TradeBook book, TradeOrder row, Feed feed, CancellationToken cancellationToken)
    {
        (Guid, int) key = (book.Trade.Id, row.Number);
        IReadOnlyList<BrokerStopOrder> active;
        try
        {
            active = feed.Active = await broker.StopOrdersAsync(feed.Credentials, false, cancellationToken);
        }
        catch (ExchangeException failed)
        {
            _repeats.Remove(key);
            logger.LogWarning("Trade {Trade}: the stop order {Number} was told a repeat, and its stop orders were not read: {Reason}", book.Trade.Id, row.Number, failed.Message);
            return (false, null);
        }

        if (await UnclaimedAsync(book, row, active, cancellationToken) is { } there)
        {
            _repeats.Remove(key);
            return (false, there.StopOrderId);
        }

        if (await UnclaimedAsync(book, row, active, cancellationToken, window: false) is { } alike)
        {
            _repeats.Remove(key);
            logger.LogWarning("Trade {Trade}: the stop order {Number} was told a repeat; {Order} alike, held by no row, was placed out of its window, so the key is kept.", book.Trade.Id, row.Number, alike.StopOrderId);
            return (false, null);
        }

        int repeats = _repeats.GetValueOrDefault(key) + 1;
        if (repeats < switches.DuplicateLimit)
        {
            _repeats[key] = repeats;
            return (false, null);
        }

        _repeats.Remove(key);
        return (true, null);
    }

    // ------------------------------------------------------------------ a position gone

    /// <summary>
    ///     An empty position without its closing fills for longer than CloseWait (design.md, decision 16): the stop orders
    ///     executed and the operations of the account give the fills the broker no longer tells by its orders; a position
    ///     there after all keeps the trade led; without any fill the trade closes «на бирже».
    /// </summary>
    private async Task FlatAsync(TradeBook book, Feed feed, DateTimeOffset now, CancellationToken cancellationToken, bool force = false)
    {
        Trade trade = book.Trade;
        if (trade.FlatSince is not { } flat || now - flat < options.CloseWait && !force)
        {
            return;
        }

        IReadOnlyList<ExchangePosition> positions = await broker.PositionsAsync(feed.Credentials, cancellationToken);
        if (positions.Any(position => position.Symbol == trade.InstrumentUid && position.Size > 0))
        {
            await trades.ChangeAsync(trade.Id, _worker, changed =>
            {
                changed.Trade.FlatSince = null;
                return true;
            }, null, cancellationToken);
            return;
        }

        IReadOnlyList<BrokerStopOrder> executed = feed.Executed = await broker.StopOrdersAsync(feed.Credentials, true, cancellationToken);
        IReadOnlyList<BrokerOperation> operations = await broker.OperationsAsync(feed.Credentials, trade.InstrumentUid, trade.OpenedAt ?? trade.CreatedAt, cancellationToken);
        TradeSide exit = trade.Side == TradeSide.Long ? TradeSide.Short : TradeSide.Long;
        TradeOrder[] stops = [.. book.Orders.Where(order => order.Purpose is TradeOrderPurpose.Stop or TradeOrderPurpose.Target && order.ExchangeOrderId is not null && executed.Any(done => done.StopOrderId == order.ExchangeOrderId))];
        TradeBook? closed = await trades.ChangeAsync(trade.Id, _worker, changed =>
        {
            if (changed.Trade.State is not (TradeState.Open or TradeState.Closing))
            {
                return false;
            }

            HashSet<string> knownTrades = [.. changed.Fills.Select(fill => fill.ExecId.Split(':')).Where(parts => parts.Length == 3).Select(parts => parts[2])];
            foreach (BrokerOperation operation in operations.Where(operation => SideOf(operation.Kind) == exit).OrderBy(operation => operation.Time))
            {
                if (changed.Trade.Numbers.Held <= 0 || operation.TradeIds.Any(knownTrades.Contains) || changed.Fills.Any(fill => fill.ExecId == $"ti:op:{operation.Id}"))
                {
                    continue;
                }

                // A stop order of the trade the broker executed names the reason; a forced close of the broker its own.
                TradeCloseReason reason = operation.Kind is BrokerOperationKind.MarginCallBuy or BrokerOperationKind.MarginCallSell
                    ? TradeCloseReason.MarginCall
                    : stops.Length == 1 ? stops[0].Purpose == TradeOrderPurpose.Stop ? TradeCloseReason.Stop : TradeCloseReason.Target : TradeCloseReason.Exchange;
                decimal quantity = Math.Min(operation.Quantity, changed.Trade.Numbers.Held);
                decimal fee = operation.Fee ?? (trade.FeeRate is { } rate ? decimal.Round(operation.Price * quantity * rate, 2) : 0m);
                changed.Fills.Add(new TradeFill($"ti:op:{operation.Id}", trade.Id, exit, operation.Price, quantity, fee, FillKind.Exit, reason, operation.Time, operation.Fee is null ? FillFeeState.Estimated : FillFeeState.Fact));
                changed.Trade.Apply(changed.Fills);
            }

            foreach (TradeOrder stop in stops)
            {
                if (changed.Orders.FirstOrDefault(order => order.Number == stop.Number) is { } current && current.CanMoveTo(TradeOrderStatus.Filled))
                {
                    changed.Put(current with { Status = TradeOrderStatus.Filled });
                }
            }

            if (changed.Trade.State is TradeState.Open or TradeState.Closing)
            {
                changed.Trade.Close(TradeCloseReason.Exchange, now, changed.Trade.Numbers.Result);
            }

            foreach (TradeOrder order in changed.Orders.Where(order => order.Purpose is TradeOrderPurpose.Entry or TradeOrderPurpose.Close && order.Status is TradeOrderStatus.Pending or TradeOrderStatus.Sent).ToList())
            {
                changed.Put(order with { Status = TradeOrderStatus.Cancelled });
            }

            return true;
        }, null, cancellationToken);
        if (closed is not null)
        {
            logger.LogWarning("Trade {Trade} on {Symbol} closed by the operations of the account: {Reason}, {Result} ₽", trade.Id, trade.Symbol, closed.Trade.CloseReason, closed.Trade.Result);
        }
    }

    private static TradeSide? SideOf(BrokerOperationKind kind)
    {
        return kind switch
        {
            BrokerOperationKind.Buy or BrokerOperationKind.MarginCallBuy => TradeSide.Long,
            BrokerOperationKind.Sell or BrokerOperationKind.MarginCallSell => TradeSide.Short,
            _ => null
        };
    }

    // ------------------------------------------------------------------ the stop orders of the closed trades

    // The stop orders of the trades that no longer hold their share (design.md, decision 6): cancelled after any close, after
    // the start and by every pass until the broker took the cancel.
    private async Task SettleAsync(IReadOnlyList<TradeBook> unsettled, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (TradeBook book in unsettled)
        {
            if (book.Orders.Where(order => order.Purpose is TradeOrderPurpose.Stop or TradeOrderPurpose.Target && order.Status is TradeOrderStatus.Pending or TradeOrderStatus.Sent).All(order => order.NextAttemptAt > now && order.Refusal is not null))
            {
                continue;
            }

            Feed? feed = book.Trade.AccountId is { } id ? _feeds.GetValueOrDefault(id) : null;
            if (feed is null && book.Trade.AccountId is { } account && await CredentialsAsync(account, cancellationToken) is ({ } found, { } credentials))
            {
                feed = new Feed(found, credentials);
            }

            await Guard(() => CancelStopsAsync(book, feed, "снята: сделка закрыта", now, cancellationToken), cancellationToken);
        }
    }

    // ------------------------------------------------------------------ the prices and the loss of the day

    private async Task PricesAsync(IReadOnlyList<TradeBook> holding, TradingCalendar calendar, DateTimeOffset now, CancellationToken cancellationToken)
    {
        HashSet<string> wanted = [.. holding.Where(book => book.Trade.State is TradeState.Open or TradeState.Closing or TradeState.Error && book.Trade.InstrumentUid is not null).Select(book => book.Trade.InstrumentUid!)];
        if (!wanted.SetEquals(_priceUids))
        {
            await ClosePricesAsync();
            _priceUids = wanted;
            if (wanted.Count > 0)
            {
                var box = new SubscriptionBox();
                try
                {
                    box.Value = await prices.OpenAsync(
                        token => PriceCredentialsAsync(token),
                        wanted,
                        ticker => _inbox.Writer.TryWrite(new Ticker(box, ticker)),
                        state => _inbox.Writer.TryWrite(new PricesChanged(box, state)),
                        cancellationToken);
                    _priceBox = box;
                    _pricesLive = true;
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogWarning(exception, "The stream of the prices of the shares did not open: the prices are read by request.");
                    _pricesLive = false;
                }
            }
        }

        // Outside the continuous trading of the main session the prices are not applied (design.md, decision 9).
        if (wanted.Count == 0 || !Session(calendar, now).Open || _pricesLive && wanted.All(_lasts.ContainsKey) || now - _pricesPolled < options.PollInterval)
        {
            return;
        }

        _pricesPolled = now;
        foreach (string uid in wanted)
        {
            if (holding.FirstOrDefault(book => book.Trade.InstrumentUid == uid)?.Trade.AccountId is { } account && _feeds.TryGetValue(account, out Feed? feed)
                                                                                                     && await broker.LastPriceAsync(feed.Credentials, uid, cancellationToken) is { } last and > 0)
            {
                _lasts[uid] = last;
            }
        }
    }

    private async Task<ExchangeCredentials?> PriceCredentialsAsync(CancellationToken cancellationToken)
    {
        foreach (Feed feed in _feeds.Values.Where(feed => feed.IdleSince is null))
        {
            if (await CredentialsOfAsync(feed.Account.Id, cancellationToken) is { } credentials)
            {
                return credentials;
            }
        }

        return null;
    }

    private async Task DayAsync(IReadOnlyList<TradeBook> holding, TradingCalendar calendar, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var unrealised = new Dictionary<Guid, decimal>();
        if (Session(calendar, now).Open)
        {
            foreach (TradeBook book in holding.Where(book => book.Trade.Numbers.Held > 0 && book.Trade.InstrumentUid is not null))
            {
                if (_lasts.TryGetValue(book.Trade.InstrumentUid!, out decimal last))
                {
                    unrealised[book.Trade.Id] = decimal.Round(book.Trade.Numbers.Unrealised(book.Trade.Side, last), 2);
                }
            }
        }

        if (unrealised.Count > 0 && now - _marked >= options.MarkInterval)
        {
            _marked = now;
            await trades.MarkAsync(_worker, unrealised, now, cancellationToken);
        }

        TradeSettings risk = await settings.GetAsync(MarketExchange.TInvest, cancellationToken);
        TradeHalt ban = await halt.GetAsync(MarketExchange.TInvest, cancellationToken);
        if (ban.Halted || risk.MaxDayLoss is not { } limit)
        {
            return;
        }

        // Outside the session the result of an open trade stays at the last price of the session (written last).
        IEnumerable<decimal> open = holding.Where(book => book.Trade.Numbers.Held > 0)
            .Select(book => unrealised.TryGetValue(book.Trade.Id, out decimal marked) ? marked : book.Trade.Unrealised ?? 0m);
        (IReadOnlyList<(DateTimeOffset ClosedAt, decimal Result)> closed, _) = await trades.DayAsync(MarketExchange.TInvest, DayLoss.Start(now, ban.LiftedAt, MarketExchange.TInvest), cancellationToken);
        var day = DayLoss.Count(closed, open, now, ban.LiftedAt, MarketExchange.TInvest);
        if (day.Loss >= limit && await halt.HaltAsync(MarketExchange.TInvest, _worker, decimal.Round(day.Loss, 2), limit, now, cancellationToken))
        {
            logger.LogWarning("The emergency stop of T-Invest went off: the loss of the day {Loss} ₽ reached {Limit} ₽. Every trade on the shares closes by the market in the main session.", decimal.Round(day.Loss, 2), limit);
        }
    }

    // ------------------------------------------------------------------ the fees

    /// <summary>
    ///     The fees of the broker that come after the fills (design.md, decision 8): the state of a done order is read after
    ///     5, 15 and 60 seconds, then every <see cref="TInvestTrading.FeeRecheck" /> until the end of its trading day; from the
    ///     next trading day the operations of the account tell it; an estimate not confirmed within three trading days is
    ///     marked so and stays.
    /// </summary>
    private async Task FeesAsync(IReadOnlyList<TradeBook> estimated, TradingCalendar calendar, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (TradeBook book in estimated)
        {
            if (book.Trade.AccountId is not { } account)
            {
                continue;
            }

            Feed? feed = _feeds.GetValueOrDefault(account);
            if (feed is null && await CredentialsAsync(account, cancellationToken) is ({ } found, { } credentials))
            {
                feed = new Feed(found, credentials);
            }

            if (feed is null)
            {
                continue;
            }

            foreach (IGrouping<string, TradeFill> order in book.Fills.Where(fill => fill.FeeState == FillFeeState.Estimated).GroupBy(fill => OrderOf(fill.ExecId) ?? fill.ExecId))
            {
                await Guard(() => FeeAsync(book, order.Key, [.. order], feed, calendar, now, cancellationToken), cancellationToken);
            }
        }
    }

    private async Task FeeAsync(TradeBook book, string orderId, IReadOnlyList<TradeFill> fills, Feed feed, TradingCalendar calendar, DateTimeOffset now, CancellationToken cancellationToken)
    {
        DateTimeOffset done = fills.Max(fill => fill.Time);
        if (_feeRead.TryGetValue(orderId, out DateTimeOffset next) && next > now)
        {
            return;
        }

        bool sameDay = TradingCalendar.DayOf(done) == TradingCalendar.DayOf(now);
        TradeOrder? order = book.Orders.FirstOrDefault(row => row.ExchangeOrderId == orderId && row.RequestId is not null);
        if (sameDay && order is not null)
        {
            // The next read is set before this one, so a read that fails waits its turn rather than going every pass (fourth
            // round of the review, finding 5, as for the entry).
            TimeSpan since = now - done;
            TimeSpan wait = FeeReads.FirstOrDefault(read => read > since);
            _feeRead[orderId] = wait > TimeSpan.Zero ? done + wait : now + switches.FeeRecheck;
            BrokerOrderState? state = await broker.OrderStateAsync(feed.Credentials, order.RequestId!.Value, book.Trade.Lot, cancellationToken);
            if (state is { Commission: > 0 } told)
            {
                // Zero from the state of an order is never a fact: it is the same as a fee not come yet.
                await TellFeeAsync(book.Trade.Id, orderId, told.Commission, false, cancellationToken);
                _feeRead.Remove(orderId);
            }

            return;
        }

        // The next trading day: the operation of the order carries its fee — a zero there is a fact.
        _feeRead[orderId] = now + switches.FeeRecheck;
        IReadOnlyList<BrokerOperation> operations = await broker.OperationsAsync(feed.Credentials, book.Trade.InstrumentUid, done.AddMinutes(-1), cancellationToken);
        HashSet<string> tradeIds = [.. fills.Select(fill => fill.ExecId.Split(':')).Where(parts => parts.Length == 3).Select(parts => parts[2])];
        if (operations.FirstOrDefault(operation => operation.Fee is not null && (operation.OrderId == orderId || operation.TradeIds.Any(tradeIds.Contains))) is { Fee: { } fee })
        {
            await TellFeeAsync(book.Trade.Id, orderId, fee, true, cancellationToken);
            _feeRead.Remove(orderId);
            return;
        }

        if (TradingDays(calendar, done, now) >= FeeDays)
        {
            await trades.ChangeAsync(book.Trade.Id, _worker, changed =>
            {
                bool marked = false;
                for (int index = 0; index < changed.Fills.Count; index++)
                {
                    if (changed.Fills[index] is { FeeState: FillFeeState.Estimated } fill && (OrderOf(fill.ExecId) ?? fill.ExecId) == orderId)
                    {
                        changed.Fills[index] = fill with { FeeState = FillFeeState.Unconfirmed };
                        marked = true;
                    }
                }

                return marked;
            }, null, cancellationToken);
            logger.LogWarning("Trade {Trade}: T-Invest did not tell the fee of order {Order} within {Days} trading days; the estimate stays.", book.Trade.Id, orderId, FeeDays);
            _feeRead.Remove(orderId);
            return;
        }

        _feeRead[orderId] = now + switches.FeeRecheck;
    }

    private static int TradingDays(TradingCalendar calendar, DateTimeOffset from, DateTimeOffset to)
    {
        int days = 0;
        for (DateOnly day = TradingCalendar.DayOf(from).AddDays(1); day <= TradingCalendar.DayOf(to); day = day.AddDays(1))
        {
            if (calendar.SessionOf(day) is not null || !calendar.Knows(day) && day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                days++;
            }
        }

        return days;
    }

    /// <summary>
    ///     The fee of an order of the broker for its fills (design.md, decision 8): laid on the fills of the order by their
    ///     value, the mark of the estimate taken away, the result counted anew — of a closed trade too. A zero is laid only
    ///     when <paramref name="confirmed" />.
    /// </summary>
    private async Task TellFeeAsync(Guid tradeId, string orderId, decimal fee, bool confirmed, CancellationToken cancellationToken)
    {
        if (fee <= 0 && !confirmed)
        {
            return;
        }

        await trades.ChangeAsync(tradeId, _worker, changed =>
        {
            int[] indexes = [.. Enumerable.Range(0, changed.Fills.Count).Where(index => (OrderOf(changed.Fills[index].ExecId) ?? changed.Fills[index].ExecId) == orderId && changed.Fills[index].Kind != FillKind.Funding)];
            decimal value = indexes.Sum(index => changed.Fills[index].Price * changed.Fills[index].Quantity);
            if (indexes.Length == 0 || value <= 0 || indexes.All(index => changed.Fills[index].FeeState == FillFeeState.Fact && changed.Fills[index].Fee == decimal.Round(fee * changed.Fills[index].Price * changed.Fills[index].Quantity / value, 2)))
            {
                return false;
            }

            decimal left = fee;
            for (int position = 0; position < indexes.Length; position++)
            {
                TradeFill fill = changed.Fills[indexes[position]];
                decimal part = position == indexes.Length - 1 ? left : decimal.Round(fee * fill.Price * fill.Quantity / value, 2);
                left -= part;
                changed.Fills[indexes[position]] = fill with { Fee = part, FeeState = FillFeeState.Fact };
            }

            changed.Trade.Reprice(changed.Fills);
            return true;
        }, null, cancellationToken);
    }

    // ------------------------------------------------------------------ the carry of the shorts

    /// <summary>
    ///     The charges of the broker for the carry of an uncovered position (design.md, decision 8): read once a trading day at
    ///     the open of the main session and at the close of each short, written once per operation and shared among the shorts
    ///     of the bench on the account open at the charge by their value, as a line of funding of each.
    /// </summary>
    private async Task CarryAsync(IReadOnlyList<TradeBook> holding, TradingCalendar calendar, DateTimeOffset now, CancellationToken cancellationToken)
    {
        HashSet<Guid> open = [.. holding.Where(book => book.Trade.Side == TradeSide.Short && book.Trade.State is TradeState.Open or TradeState.Closing).Select(book => book.Trade.Id)];
        Guid[] gone = [.. _shorts.Keys.Where(id => !open.Contains(id))];
        DateOnly today = TradingCalendar.DayOf(now);
        bool daily = Session(calendar, now).Open && _carryDay != today && _shorts.Count > 0;
        if (gone.Length == 0 && !daily)
        {
            return;
        }

        if (daily)
        {
            _carryDay = today;
        }

        foreach (Guid account in _shorts.Where(pair => daily || gone.Contains(pair.Key)).Select(pair => pair.Value.Account).Distinct().ToList())
        {
            if (await CredentialsAsync(account, cancellationToken) is not (_, { } credentials))
            {
                continue;
            }

            KeyValuePair<Guid, (Guid Account, DateTimeOffset Opened)>[] shorts = [.. _shorts.Where(pair => pair.Value.Account == account)];
            DateTimeOffset from = shorts.Min(pair => pair.Value.Opened);
            IReadOnlyList<BrokerOperation> operations = await broker.OperationsAsync(credentials, null, from, cancellationToken);
            foreach (BrokerOperation charge in operations.Where(operation => operation.Kind == BrokerOperationKind.CarryFee))
            {
                decimal amount = Math.Abs(charge.Payment);
                if (amount == 0 || !await trades.CarryOnceAsync(charge.Id, account, amount, charge.Time, cancellationToken))
                {
                    continue;
                }

                await ShareCarryAsync(charge, amount, shorts.Select(pair => pair.Key).ToList(), cancellationToken);
            }
        }

        foreach (Guid id in gone)
        {
            _shorts.Remove(id);
        }
    }

    private async Task ShareCarryAsync(BrokerOperation charge, decimal amount, IReadOnlyList<Guid> shorts, CancellationToken cancellationToken)
    {
        var held = new List<(Guid Id, decimal Value)>();
        foreach (Guid id in shorts)
        {
            if (await trades.FindAsync(id, cancellationToken) is { OpenedAt: { } opened } trade && opened <= charge.Time && (trade.ClosedAt is null || trade.ClosedAt > charge.Time))
            {
                held.Add((id, trade.Quantity * (trade.Numbers.EntryPrice ?? trade.ClickPrice)));
            }
        }

        decimal total = held.Sum(item => item.Value);
        if (held.Count == 0 || total <= 0)
        {
            logger.LogInformation("The charge {Operation} of T-Invest for the carry ({Amount} ₽) is of no short of the bench.", charge.Id, amount);
            return;
        }

        decimal left = amount;
        for (int index = 0; index < held.Count; index++)
        {
            (Guid id, decimal value) = held[index];
            decimal part = index == held.Count - 1 ? left : decimal.Round(amount * value / total, 2);
            left -= part;
            await trades.ChangeAsync(id, _worker, changed =>
            {
                string exec = $"ti:carry:{charge.Id}";
                if (changed.Fills.Any(fill => fill.ExecId == exec))
                {
                    return false;
                }

                changed.Fills.Add(new TradeFill(exec, id, changed.Trade.Side, 0m, 0m, part, FillKind.Funding, null, charge.Time));
                changed.Trade.Reprice(changed.Fills);
                return true;
            }, [$"ti:carry:{charge.Id}"], cancellationToken);
            logger.LogInformation("Trade {Trade}: the charge for the carry {Part} ₽ of {Amount} ₽ ({Operation}).", id, part, amount, charge.Id);
        }
    }

    // ------------------------------------------------------------------ the end

    // The account and its key: of its stream when it has one, otherwise read and decrypted; null once the account is removed
    // or is not of T-Invest.
    private async Task<(ExchangeAccount? Account, ExchangeCredentials? Credentials)> CredentialsAsync(Guid id, CancellationToken cancellationToken)
    {
        if (_feeds.TryGetValue(id, out Feed? feed))
        {
            return (feed.Account, feed.Credentials);
        }

        if (await accounts.FindAsync(id, cancellationToken) is not { Exchange: MarketExchange.TInvest, BrokerAccount: { } number } account
            || await accounts.SecretAsync(id, cancellationToken) is not { } secret)
        {
            return (null, null);
        }

        try
        {
            return (account, ExchangeCredentials.TInvest(protector.Reveal(account.Id, secret), number));
        }
        catch (SecretUnreadableException exception)
        {
            logger.LogError(exception, "The token of account {Account} does not decrypt: its trades on the shares are not led.", account.Name);
            return (null, null);
        }
    }

    // The token read anew at each opening of a stream (design.md, decision 11).
    private async Task<ExchangeCredentials?> CredentialsOfAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await accounts.FindAsync(id, cancellationToken) is not { Exchange: MarketExchange.TInvest, BrokerAccount: { } number } account
            || await accounts.SecretAsync(id, cancellationToken) is not { } secret)
        {
            return null;
        }

        try
        {
            return ExchangeCredentials.TInvest(protector.Reveal(account.Id, secret), number);
        }
        catch (SecretUnreadableException)
        {
            return null;
        }
    }

    private TimeSpan Backoff(int attempt)
    {
        double seconds = Math.Pow(2, Math.Min(attempt, 10));
        return TimeSpan.FromSeconds(Math.Min(seconds, options.MaxBackoff.TotalSeconds));
    }

    private static async Task DropStreamAsync(Feed feed)
    {
        if (feed.Subscription is { } subscription)
        {
            feed.Box = null;
            await subscription.DisposeAsync();
        }
    }

    private async Task ClosePricesAsync()
    {
        if (_priceBox?.Value is { } subscription)
        {
            await subscription.DisposeAsync();
        }

        _priceBox = null;
        _pricesLive = false;
        _priceUids.Clear();
        _lasts.Clear();
    }

    private async Task CloseAllAsync()
    {
        foreach (Feed feed in _feeds.Values)
        {
            try
            {
                await DropStreamAsync(feed);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "The stream of account {Account} at T-Invest did not close well.", feed.Account.Name);
            }
        }

        _feeds.Clear();
        try
        {
            await ClosePricesAsync();
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "The stream of the prices of the shares did not close well.");
        }
    }

    /// <summary>
    ///     An account of T-Invest the loop leads: its token while it has trades, its stream, how it is read now, the stop
    ///     orders read last, and the times of its reads.
    /// </summary>
    private sealed class Feed(ExchangeAccount account, ExchangeCredentials credentials)
    {
        public ExchangeAccount Account { get; } = account;

        public ExchangeCredentials Credentials { get; } = credentials;

        public SubscriptionBox? Box { get; set; }

        public IExchangeSubscription? Subscription => Box?.Value;

        public string? Mode { get; set; }

        public bool StreamLive { get; set; }

        /// <summary>
        ///     Whether the guard of the stop should look at the trades of the account on the next pass: an entry filled, a
        ///     position told by the stream.
        /// </summary>
        public bool GuardDue { get; set; }

        /// <summary>
        ///     The active stop orders of the account read last; null when they are to be read again.
        /// </summary>
        public IReadOnlyList<BrokerStopOrder>? Active { get; set; }

        /// <summary>
        ///     The executed stop orders of the account read last; null when they are to be read again.
        /// </summary>
        public IReadOnlyList<BrokerStopOrder>? Executed { get; set; }

        public DateTimeOffset Polled { get; set; } = DateTimeOffset.MinValue;

        public DateTimeOffset Reconciled { get; set; } = DateTimeOffset.MinValue;

        public DateTimeOffset ReopenAt { get; set; } = DateTimeOffset.MinValue;

        public DateTimeOffset? IdleSince { get; set; }
    }

    // The stream a message belongs to, known to the handlers before OpenAsync returns; a message of an old stream is dropped.
    private sealed class SubscriptionBox
    {
        public IExchangeSubscription? Value { get; set; }
    }

    private abstract record Signal;

    private sealed record Message(Guid AccountId, SubscriptionBox Box, ExchangeMessage Content) : Signal;

    private sealed record StreamChanged(Guid AccountId, SubscriptionBox Box, ExchangeStreamState State) : Signal;

    private sealed record Ticker(SubscriptionBox Box, ExchangeTicker Prices) : Signal;

    private sealed record PricesChanged(SubscriptionBox Box, ExchangeStreamState State) : Signal;
}
