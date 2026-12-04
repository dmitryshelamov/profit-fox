using System.Threading.Channels;

using Microsoft.Extensions.Logging;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Ports.Security;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Exceptions;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Application.Services.Trades;

/// <summary>
///     The trading Worker while it holds its lease (change take-idea-trades, design.md, decisions 2, 3, 4, 8, 10 and 11). One
///     loop takes, in their order, what the streams tell — they only put it in its queue — and every
///     <see cref="TradingSettings.Tick" /> reads the base: the orders to send, the trades past their end, the accounts whose
///     stream should open or close. A stream of an account opens with its first trade that holds a pair and closes
///     <see cref="TradingSettings.StreamIdle" /> after the last; the stream is the main path, REST reads the account after the
///     subscription — so nothing between them is lost —, after every break, every <see cref="TradingSettings.ControlInterval" />
///     while the stream lives, and every <see cref="TradingSettings.PollInterval" /> while there is none. The orders of an
///     account go once its stream opened and REST read it, or once it is polled. Without trades there are no connections and
///     no calls of the exchange. A write under a lost lease throws, and every stream is closed.
///     <para>
///         The protection of the profit (change add-profit-protection, design.md, decisions 4 to 7) goes by the plan of a
///         trade only, so a trade without one is led by the same calls as before: once the entry of a trade of a plan ended,
///         its prices are counted once from the mean price and the fee of the entry, the orders of its levels are written,
///         then sent, then its trailing stop; the last price of the stream moves its stop to the breakeven once it passes the
///         trigger; the orders of the levels are cancelled before a close of the bench and, every tick, for every trade that
///         no longer holds its pair.
///     </para>
/// </summary>
public sealed class Trader(
    ITradeRepository trades,
    ITradeHaltRepository halt,
    ITradeSettingsRepository settings,
    IExchangeAccountRepository accounts,
    IExchangeTrading trading,
    IExchangeMarket market,
    IExchangeStream streams,
    IExchangePriceStream prices,
    ISecretProtector protector,
    TradingSettings options,
    TimeProvider time,
    ILogger<Trader> logger)
{
    /// <summary>
    ///     How far back a read of the fills goes before the cursor: the clocks of the exchange and of the bench may differ.
    /// </summary>
    private static readonly TimeSpan Overlap = TimeSpan.FromMinutes(1);

    private readonly Channel<Signal> _inbox = Channel.CreateUnbounded<Signal>(new UnboundedChannelOptions { SingleReader = true });

    // The accounts of another exchange with a trade the Worker was told of once: the warning is written once per account.
    private readonly HashSet<Guid> _foreign = [];
    private readonly Dictionary<Guid, Feed> _feeds = [];
    private readonly Dictionary<string, IExchangeSubscription> _priceStreams = new Dictionary<string, IExchangeSubscription>(StringComparer.Ordinal);
    private readonly Dictionary<string, decimal> _marks = new Dictionary<string, decimal>(StringComparer.Ordinal);

    // The last prices of the stream: the moves of the stops to the breakeven are checked by them (change
    // add-profit-protection, design.md, decision 4).
    private readonly Dictionary<string, decimal> _lasts = new Dictionary<string, decimal>(StringComparer.Ordinal);
    private readonly TradeEventHandler _handler = new TradeEventHandler(trades, time, logger);
    private readonly Dictionary<Guid, DateTimeOffset> _unfilled = [];
    private readonly Dictionary<Guid, DateTimeOffset> _restChecked = [];

    // When the exchange was last asked about a sent add of a trade that has no answer within the wait (change add-to-trade).
    private readonly Dictionary<Guid, DateTimeOffset> _addsAsked = [];

    // The prices of the plans of the trades, counted once their entry ended (design.md, decision 3).
    private readonly Dictionary<Guid, (ProfitPlan Plan, decimal Entered, decimal? Entry, ProfitPlanPricing Prices)> _pricing = [];

    // The pairs with an open trade whose stop waits to be moved to the breakeven: only their last prices read the base.
    private readonly HashSet<string> _breakevens = new HashSet<string>(StringComparer.Ordinal);

    // A move to the breakeven Bybit refused (review of the main session, finding 2): the next one goes once the price came
    // back short of the trigger and passed it again, or after a pause that grows.
    private readonly Dictionary<Guid, Retry> _breakevenRetries = [];

    // A trailing stop Bybit did not answer (finding 6): the next send goes after a pause that grows.
    private readonly Dictionary<Guid, Retry> _trailingRetries = [];

    // An entry the exchange ended with less than its quantity (finding 3): since when what entered has not changed.
    private readonly Dictionary<Guid, (decimal Entered, DateTimeOffset Since)> _entries = [];
    // What the fills of an add told filled held when first seen so, per trade (review of the main session).
    private readonly Dictionary<Guid, (int Number, decimal Filled, DateTimeOffset Since)> _addFills = [];
    // The trades whose late fills of an add are read on this pass before the add is settled with a part.
    private readonly HashSet<Guid> _addFillsRead = [];
    private bool _pricesLive = true;
    private DateTimeOffset _pricesPolled = DateTimeOffset.MinValue;
    private DateTimeOffset _marked = DateTimeOffset.MinValue;
    private string _worker = "";

    /// <summary>
    ///     Leads the trades until <paramref name="cancellationToken" /> is cancelled or the lease is lost.
    /// </summary>
    /// <exception cref="LeaseLostException">A write found the lease of another Worker.</exception>
    public async Task RunAsync(string worker, CancellationToken cancellationToken)
    {
        _worker = worker;
        logger.LogInformation("Worker {Worker} leads the trades.", worker);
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

                while (_inbox.Reader.TryRead(out Signal? signal))
                {
                    await Guard(() => TakeAsync(signal, cancellationToken), cancellationToken);
                }

                if (time.GetUtcNow() >= next)
                {
                    await Guard(() => TickAsync(cancellationToken), cancellationToken);
                    next = time.GetUtcNow() + options.Tick;
                }
            }
        }
        finally
        {
            await CloseAllAsync();
            logger.LogInformation("Worker {Worker} no longer leads the trades.", worker);
        }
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
            logger.LogError(exception, "A step of the trading Worker failed.");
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
                    await HandleAsync(feed, message.Content, MessageSource.Stream, cancellationToken);
                }

                break;
            case StreamChanged changed:
                if (_feeds.TryGetValue(changed.AccountId, out Feed? lost) && lost.Box == changed.Box)
                {
                    await StreamStateAsync(lost, changed.State, cancellationToken);
                }

                break;
            case Ticker ticker:
                if (ticker.Prices.Mark is { } mark)
                {
                    _marks[ticker.Prices.Symbol] = mark;
                }

                if (ticker.Prices.Last is { } last)
                {
                    _lasts[ticker.Prices.Symbol] = last;
                    if (_breakevens.Contains(ticker.Prices.Symbol))
                    {
                        await BreakevenAsync(ticker.Prices.Symbol, last, cancellationToken);
                    }
                }

                break;
            case PricesChanged prices:
                _pricesLive = prices.State != ExchangeStreamState.Lost && prices.State != ExchangeStreamState.Closed;
                if (prices.State == ExchangeStreamState.Closed)
                {
                    await ClosePricesAsync();
                }

                break;
        }
    }

    private async Task HandleAsync(Feed feed, ExchangeMessage message, MessageSource source, CancellationToken cancellationToken)
    {
        IReadOnlyList<TradeBook> holding = await trades.HoldingAsync(Exchange.Bybit, cancellationToken);
        StopRequest? stop = await _handler.HandleAsync(_worker, feed.Account.Id, message, source, holding, cancellationToken);
        if (message is ExchangePosition position)
        {
            feed.Unrealised[position.Symbol] = position.Unrealised ?? 0m;
            feed.Stops[position.Symbol] = position.Size > 0 ? position.Stop : null;
            if (position.MarkPrice is { } mark)
            {
                feed.Marks[position.Symbol] = mark;
            }
        }

        if (stop is not null)
        {
            ExchangeAnswer answer = await trading.SetStopAsync(feed.Credentials, stop.Symbol, stop.Stop, cancellationToken);
            await _handler.StopAnsweredAsync(_worker, stop, answer.Taken, answer.Reason, cancellationToken);
        }
    }

    private async Task StreamStateAsync(Feed feed, ExchangeStreamState state, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        switch (state)
        {
            case ExchangeStreamState.Lost:
                logger.LogWarning("The stream of account {Account} is lost: the account is polled.", feed.Account.Name);
                feed.StreamLive = false;
                await ModeAsync(feed, FeedMode.Poll, cancellationToken);
                feed.Polled = DateTimeOffset.MinValue;
                break;
            case ExchangeStreamState.Restored:
                logger.LogInformation("The stream of account {Account} is back: REST reads it once.", feed.Account.Name);
                feed.StreamLive = true;
                await SyncAsync(feed, cancellationToken);
                break;
            case ExchangeStreamState.Closed:
                logger.LogWarning("The stream of account {Account} is closed by the package: it opens anew, the account is polled meanwhile.", feed.Account.Name);
                feed.StreamLive = false;
                await DropStreamAsync(feed);
                await ModeAsync(feed, FeedMode.Poll, cancellationToken);
                feed.Polled = DateTimeOffset.MinValue;
                feed.ReopenAt = now + Backoff(feed.Reopens++);
                break;
        }
    }

    // ------------------------------------------------------------------ the tick

    private async Task TickAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        IReadOnlyList<TradeBook> holding = await trades.HoldingAsync(Exchange.Bybit, cancellationToken);
        // Each part on its own: a failure of one — Bybit or the base did not answer — does not stop the others.
        await Guard(() => FeedsAsync(holding, now, cancellationToken), cancellationToken);
        holding = await trades.HoldingAsync(Exchange.Bybit, cancellationToken);
        Watch(holding);
        TradeHalt ban = await halt.GetAsync(Exchange.Bybit, cancellationToken);
        TradeSettings risk = await settings.GetAsync(Exchange.Bybit, cancellationToken);
        foreach (TradeBook book in holding)
        {
            if (book.Trade.AccountId is { } account && _feeds.TryGetValue(account, out Feed? feed) && feed.Mode != FeedMode.Opening)
            {
                await Guard(() => LeadAsync(book, feed, ban, risk, now, cancellationToken), cancellationToken);
            }
        }

        await Guard(() => PricesAsync(holding, now, cancellationToken), cancellationToken);
        await Guard(() => DayAsync(now, cancellationToken), cancellationToken);
        await Guard(() => SettleAsync(cancellationToken), cancellationToken);
    }

    // The streams and the polls of the accounts with trades that hold their pairs.
    private async Task FeedsAsync(IReadOnlyList<TradeBook> holding, DateTimeOffset now, CancellationToken cancellationToken)
    {
        HashSet<Guid> wanted = [.. holding.Select(book => book.Trade.AccountId).OfType<Guid>()];
        foreach (Guid id in wanted.Where(id => !_feeds.ContainsKey(id)))
        {
            if (await accounts.FindAsync(id, cancellationToken) is not { } account || await accounts.SecretAsync(id, cancellationToken) is not { } secret)
            {
                continue;
            }

            // An account of another exchange is never led on Bybit (change add-tinvest-accounts, design.md, decision 4): a trade
            // of it can only be a row written past the API.
            if (account.Exchange != Exchange.Bybit)
            {
                if (_foreign.Add(id))
                {
                    logger.LogWarning("Account {Account} is of {Exchange}, not of Bybit: its trades are not led.", account.Name, account.Exchange);
                }

                continue;
            }

            ExchangeCredentials credentials;
            try
            {
                credentials = new ExchangeCredentials(account.BybitKey, protector.Reveal(account.Id, secret));
            }
            catch (SecretUnreadableException exception)
            {
                logger.LogError(exception, "The secret of account {Account} does not decrypt: its trades are not led.", account.Name);
                continue;
            }

            var feed = new Feed(account, credentials) { Cursor = account.FillsCursorAt ?? holding.Where(book => book.Trade.AccountId == id).Min(book => book.Trade.CreatedAt) };
            _feeds[id] = feed;
            await Guard(() => OpenStreamAsync(feed, cancellationToken), cancellationToken);
        }

        foreach (Feed feed in _feeds.Values.ToList())
        {
            await Guard(() => FeedAsync(feed, wanted, now, cancellationToken), cancellationToken);
        }
    }

    // The stream or the poll of one account: its idle close, the reopening of its stream, its poll and its control.
    private async Task FeedAsync(Feed feed, HashSet<Guid> wanted, DateTimeOffset now, CancellationToken cancellationToken)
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
                logger.LogInformation("Account {Account} has no trades: its stream closes.", feed.Account.Name);
                await DropStreamAsync(feed);
                _feeds.Remove(feed.Account.Id);
                await accounts.SetFeedAsync(feed.Account.Id, null, now, _worker, cancellationToken);
                return;
            }
        }

        if (feed.Mode is FeedMode.Poll or FeedMode.Opening)
        {
            if (feed.Subscription is null && now >= feed.ReopenAt)
            {
                await OpenStreamAsync(feed, cancellationToken);
            }

            if (feed.Mode is FeedMode.Poll or FeedMode.Opening && now - feed.Polled >= options.PollInterval)
            {
                feed.Polled = now;
                await SyncAsync(feed, cancellationToken);
            }
        }
        else if (feed.Mode == FeedMode.Stream && now - feed.Reconciled >= options.ControlInterval)
        {
            await SyncAsync(feed, cancellationToken);
        }
    }

    private async Task OpenStreamAsync(Feed feed, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        FeedMode before = feed.Mode;
        feed.Mode = FeedMode.Opening;
        var subscription = new SubscriptionBox();
        using var wait = new CancellationTokenSource(options.StreamOpenWait, time);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, wait.Token);
        try
        {
            Guid id = feed.Account.Id;
            subscription.Value = await streams.OpenAsync(
                feed.Credentials,
                message => _inbox.Writer.TryWrite(new Message(id, subscription, message)),
                state => _inbox.Writer.TryWrite(new StreamChanged(id, subscription, state)),
                both.Token);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "The stream of account {Account} did not open: the account is polled.", feed.Account.Name);
            feed.StreamLive = false;
            feed.Mode = before == FeedMode.Opening ? FeedMode.Poll : before;
            await ModeAsync(feed, FeedMode.Poll, cancellationToken);
            feed.ReopenAt = now + Backoff(feed.Reopens++);
            return;
        }

        feed.Box = subscription;
        feed.StreamLive = true;
        // The subscription goes before the read of REST: an event between them is not lost, and its repeat is dropped.
        await SyncAsync(feed, cancellationToken);
    }

    /// <summary>
    ///     Reads the account by REST and puts it on the stream when its stream lives, or on the poll. A read that fails leaves
    ///     the account on the poll, so the next round of the poll reads it again and its trades are led meanwhile; only a lost
    ///     lease goes up.
    /// </summary>
    private async Task SyncAsync(Feed feed, CancellationToken cancellationToken)
    {
        try
        {
            await ReconcileAsync(feed, cancellationToken);
        }
        catch (Exception exception) when (exception is not LeaseLostException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "REST did not read account {Account}: it is polled.", feed.Account.Name);
            feed.Polled = time.GetUtcNow();
            if (feed.Mode != FeedMode.Poll)
            {
                await ModeAsync(feed, FeedMode.Poll, cancellationToken);
            }

            return;
        }

        feed.Reconciled = time.GetUtcNow();
        if (feed.StreamLive && feed.Subscription is not null)
        {
            if (feed.Mode != FeedMode.Stream)
            {
                await ModeAsync(feed, FeedMode.Stream, cancellationToken);
                logger.LogInformation("Account {Account} is on the stream.", feed.Account.Name);
            }

            feed.Reopens = 0;
        }
        else if (feed.Mode != FeedMode.Poll)
        {
            await ModeAsync(feed, FeedMode.Poll, cancellationToken);
        }
    }

    private async Task ModeAsync(Feed feed, FeedMode mode, CancellationToken cancellationToken)
    {
        // The mode in memory changes first: a failed write to the base does not leave the account unled.
        feed.Mode = mode;
        await accounts.SetFeedAsync(feed.Account.Id, mode == FeedMode.Stream ? "stream" : "poll", time.GetUtcNow(), _worker, cancellationToken);
    }

    /// <summary>
    ///     Reads the account by REST and gives what it read to the handler as the stream would: the fills from the cursor, then
    ///     the positions — of every trade that holds its pair, an empty one when the exchange has none —, then the orders sent
    ///     and not ended.
    /// </summary>
    private async Task ReconcileAsync(Feed feed, CancellationToken cancellationToken)
    {
        // From the cursor, but never before the earliest trade that holds a pair of the account: an old cursor would read a
        // window of Bybit that ends before the fills of now.
        DateTimeOffset? earliest = (await trades.HoldingAsync(Exchange.Bybit, cancellationToken)).Where(book => book.Trade.AccountId == feed.Account.Id).Select(book => (DateTimeOffset?)book.Trade.CreatedAt).Min();
        DateTimeOffset cursor = feed.Cursor ?? earliest ?? time.GetUtcNow();
        DateTimeOffset from = (earliest is { } first && first > cursor ? first : cursor) - Overlap;
        IReadOnlyList<ExchangeFill> fills = await trading.FillsAsync(feed.Credentials, from, cancellationToken);
        foreach (ExchangeFill fill in fills.OrderBy(fill => fill.Time))
        {
            await HandleAsync(feed, fill, MessageSource.Rest, cancellationToken);
        }

        if (fills.Count > 0 && fills.Max(fill => fill.Time) is var last && last > (feed.Cursor ?? DateTimeOffset.MinValue))
        {
            feed.Cursor = last;
            await accounts.SetFillsCursorAsync(feed.Account.Id, last, _worker, cancellationToken);
        }

        IReadOnlyList<ExchangePosition> positions = await trading.PositionsAsync(feed.Credentials, null, cancellationToken);
        IReadOnlyList<TradeBook> holding = [.. (await trades.HoldingAsync(Exchange.Bybit, cancellationToken)).Where(book => book.Trade.AccountId == feed.Account.Id)];
        foreach (TradeBook book in holding.Where(book => book.Trade.State is TradeState.Open or TradeState.Closing))
        {
            ExchangePosition position = positions.FirstOrDefault(found => found.Symbol == book.Trade.Symbol && found.OneWay) ?? ExchangePosition.Empty(book.Trade.Symbol);
            await HandleAsync(feed, position, MessageSource.Rest, cancellationToken);
        }

        foreach (TradeBook book in holding)
        {
            foreach (TradeOrder order in book.Orders.Where(order => order.Status == TradeOrderStatus.Sent))
            {
                if (await trading.OrderAsync(feed.Credentials, book.Trade.Symbol, order.LinkId, cancellationToken) is { } update)
                {
                    await HandleAsync(feed, update, MessageSource.Rest, cancellationToken);
                }
            }
        }
    }

    // ------------------------------------------------------------------ a trade

    private async Task LeadAsync(TradeBook book, Feed feed, TradeHalt ban, TradeSettings risk, DateTimeOffset now, CancellationToken cancellationToken)
    {
        book = await LossLimitAsync(book, risk, cancellationToken);
        Trade trade = book.Trade;
        switch (trade.State)
        {
            case TradeState.Pending:
                await EntryAsync(book, feed, ban, risk, now, cancellationToken);
                break;
            case TradeState.Open:
                // An add to the position goes, is given up or settled before the stop and the plan (change add-to-trade,
                // design.md, decisions 3 to 5): its stop and plan counted anew go on this pass.
                book = await GuardedAddsAsync(book, feed, ban, risk, now, cancellationToken);
                trade = book.Trade;
                TradeCloseReason? close = ban.Halted ? TradeCloseReason.Halt : trade.Until is { } until && until <= now ? TradeCloseReason.Time : null;
                if (close is null && trade.StopMoved)
                {
                    book = await MovedStopAsync(book, feed, now, cancellationToken);
                    if (book.Trade.State != TradeState.Open)
                    {
                        await FlatAsync(book, feed, now, cancellationToken);
                        break;
                    }
                }

                if (close is { } reason)
                {
                    // The end is checked again under the lock of the trade: the owner may have moved it after this pass read
                    // it (change add-trade-window, design.md, decision 4). The emergency stop does not look at the end.
                    TradeBook? changed = await trades.ChangeAsync(
                        trade.Id,
                        _worker,
                        book => reason == TradeCloseReason.Time ? TradeEventHandler.AddTimeClose(book, now) : TradeEventHandler.AddClose(book, reason, now),
                        null,
                        cancellationToken);
                    if (changed?.Trade.State == TradeState.Closing)
                    {
                        logger.LogInformation("Trade {Trade} on {Symbol} closes: {Reason}.", trade.Id, trade.Symbol, reason);
                    }
                }
                else if (!trade.Plan.Empty || trade.Trailing == TrailingState.Clearing || book.Orders.Any(Withdrawn))
                {
                    await PlanAsync(book, feed, now, cancellationToken);
                }

                await FlatAsync(book, feed, now, cancellationToken);
                break;
            case TradeState.Closing:
                book = await GuardedAddsAsync(book, feed, ban, risk, now, cancellationToken);
                if (book.Orders.FirstOrDefault(order => order.Purpose == TradeOrderPurpose.Close && order.Status == TradeOrderStatus.Pending) is { } pending && pending.NextAttemptAt <= now)
                {
                    await CloseAsync(book, pending, feed, now, cancellationToken);
                }
                else if (trade.Numbers.Held > 0 && !book.Orders.Any(order => order.Purpose == TradeOrderPurpose.Close && order.Status is TradeOrderStatus.Pending or TradeOrderStatus.Sent))
                {
                    await RestAsync(book, feed, now, cancellationToken);
                }

                await FlatAsync(book, feed, now, cancellationToken);
                break;
        }
    }

    /// <summary>
    ///     Brings the stop of a trade waiting for its entry or open to the limit of the loss of the settings (change
    ///     apply-loss-limit-to-open-trades, design.md, decision 3): a trade whose stop was counted by another limit — or by one
    ///     not known — is counted anew under its lock by the step of the price of its pair; without the rules of the pair it
    ///     waits for the next pass. A stop set by hand stays and only the limit is kept, so nothing goes to the exchange (change
    ///     hand-stop-over-loss-limit, design.md, decision 3). A trade waiting for its entry sends its new stop with the entry, unless the entry may have
    ///     gone already: then the stop is marked to be sent once the trade is open. The trade as it is now.
    /// </summary>
    private async Task<TradeBook> LossLimitAsync(TradeBook book, TradeSettings risk, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        if (trade.State is not (TradeState.Pending or TradeState.Open) || risk.MaxLossPercent is not { } percent || trade.LossLimit == percent)
        {
            return book;
        }

        if (await market.RulesAsync(trade.Symbol, cancellationToken) is not { } rules)
        {
            logger.LogWarning("Trade {Trade} on {Symbol}: the rules of the pair are not known, its stop is counted by the limit of the loss {Percent} % on a later pass.", trade.Id, trade.Symbol, percent);
            return book;
        }

        decimal before = trade.Stop;
        TradeBook? changed = await trades.ChangeAsync(trade.Id, _worker, current =>
        {
            if (current.Trade.State is not (TradeState.Pending or TradeState.Open) || current.Trade.LossLimit == percent)
            {
                return false;
            }

            decimal was = current.Trade.Stop;
            bool counted = current.Trade.Recount(percent, rules.TickSize);
            // An entry that may be at the exchange took the stop of before with it: the new one goes once the trade is open.
            if (current.Trade.State == TradeState.Pending && current.Trade.Stop != was
                                                          && current.Orders.FirstOrDefault(order => order.Number == 1) is { } entry && (entry.Attempts > 0 || entry.Status != TradeOrderStatus.Pending))
            {
                current.Trade.StopMoved = true;
            }

            return counted;
        }, null, cancellationToken);
        if (changed is null)
        {
            return book;
        }

        if (changed.Trade.Stop != before)
        {
            logger.LogInformation("Trade {Trade} on {Symbol}: the limit of the loss is {Percent} %, the stop goes from {Before} to {Stop} ({Source}).", trade.Id, trade.Symbol, percent, before, changed.Trade.Stop, changed.Trade.StopSource);
        }

        return changed;
    }

    /// <summary>
    ///     Puts the stop counted anew of an open trade on the exchange, nearer or farther than the one there (design.md,
    ///     decision 4): a stop moved to the breakeven and taken stays in force and nothing goes; a stop no longer on the side of
    ///     the loss from the price of the pair — of Bybit now, or the mark of the stream — closes the trade by the market «по
    ///     пределу потери»; otherwise the stop goes, and a refusal is counted as the guard of the stop counts it. Without a price
    ///     or an answer it goes again on the next pass. The trade as it is now.
    /// </summary>
    private async Task<TradeBook> MovedStopAsync(TradeBook book, Feed feed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        if (!trade.StopInForce)
        {
            // The breakeven is nearer than the stop of the trade (change edit-trade-stop-and-plan, design.md, decision 3). A move
            // to the breakeven not confirmed yet may still be refused, and then the stop of the trade goes.
            if (trade.BreakevenAt is null)
            {
                return book;
            }

            return await trades.ChangeAsync(trade.Id, _worker, changed => Unmark(changed.Trade), null, cancellationToken) ?? book;
        }

        decimal? price;
        try
        {
            price = await market.PriceAsync(trade.Symbol, cancellationToken);
        }
        catch (ExchangeUnavailableException exception)
        {
            logger.LogWarning(exception, "Bybit did not give the price of {Symbol}: the mark of its last position is taken for the stop of trade {Trade}.", trade.Symbol, trade.Id);
            price = null;
        }

        if (price is not > 0)
        {
            price = feed.Marks.TryGetValue(trade.Symbol, out decimal mark) ? mark : null;
        }

        if (price is not { } known)
        {
            return book;
        }

        decimal stop = trade.Stop;
        if ((known - stop) * (int)trade.Side <= 0)
        {
            TradeBook? closing = await trades.ChangeAsync(trade.Id, _worker, changed =>
            {
                if (!Moved(changed.Trade, stop))
                {
                    return false;
                }

                changed.Trade.StopMoved = false;
                // A stop of the idea or one the owner set by hand closes «по стопу», one at the limit «по пределу потери»
                // (change hand-stop-over-loss-limit, design.md, decision 7; spec trade-risk «Стоп идеи сделки за ценой»).
                TradeEventHandler.AddClose(changed, changed.Trade.StopSource == StopSource.Limit ? TradeCloseReason.LossLimit : TradeCloseReason.Stop, now);
                return true;
            }, null, cancellationToken);
            logger.LogWarning("Trade {Trade} on {Symbol}: the price {Price} is past its new stop {Stop} ({Source}), it closes by the market.", trade.Id, trade.Symbol, known, stop, trade.StopSource);
            return closing ?? book;
        }

        logger.LogInformation("Trade {Trade} on {Symbol}: the stop counted anew {Stop} goes to Bybit, the price is {Price}.", trade.Id, trade.Symbol, stop, known);
        ExchangeAnswer answer = await trading.SetStopAsync(feed.Credentials, trade.Symbol, stop, cancellationToken);
        if (answer.Kind == ExchangeAnswerKind.Temporary)
        {
            logger.LogWarning("Bybit did not answer the stop {Stop} of trade {Trade}: it goes again on the next pass. {Reason}", stop, trade.Id, answer.Reason);
            return book;
        }

        // As the guard of the stop counts it (TradeEventHandler.StopAnsweredAsync): a refusal adds one, the last attempt
        // closes the trade «без стопа»; the stop stays marked and goes again on the next pass.
        TradeBook? answered = await trades.ChangeAsync(trade.Id, _worker, changed =>
        {
            Trade current = changed.Trade;
            if (!Moved(current, stop))
            {
                return false;
            }

            if (answer.Taken)
            {
                current.StopMoved = false;
                current.StopFailures = 0;
                current.StopRefusal = null;
                return true;
            }

            current.StopFailures++;
            current.StopRefusal = $"Bybit: {answer.Reason}";
            logger.LogWarning("Bybit did not take the stop {Stop} of trade {Trade} on {Symbol} ({Failures} of {Attempts}): {Reason}", stop, current.Id, current.Symbol, current.StopFailures, current.StopAttempts, answer.Reason);
            if (current.StopFailures >= current.StopAttempts)
            {
                current.StopMoved = false;
                TradeEventHandler.AddClose(changed, TradeCloseReason.NoStop, now);
            }

            return true;
        }, null, cancellationToken);
        return answered ?? book;
    }

    // The trade is open with the stop counted anew still to be sent, and it is in force rather than the breakeven.
    private static bool Moved(Trade trade, decimal stop)
    {
        return trade is { State: TradeState.Open, StopMoved: true, StopInForce: true } && trade.Stop == stop;
    }

    private static bool Unmark(Trade trade)
    {
        if (!trade.StopMoved)
        {
            return false;
        }

        trade.StopMoved = false;
        return true;
    }

    private async Task EntryAsync(TradeBook book, Feed feed, TradeHalt ban, TradeSettings risk, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        if (book.Orders.FirstOrDefault(order => order.Number == 1) is not { } entry)
        {
            return;
        }

        bool late = now - trade.CreatedAt >= trade.EntryWait;
        if (entry.Status == TradeOrderStatus.Pending)
        {
            // An entry that has not gone is given up under the ban and past its wait («Вход не ждёт»); before each send the
            // price and the end are read anew, and an entry that no longer fits the risk is given up too.
            string? reason = ban.Halted ? "стоп-кран" : late ? "вход не ушёл вовремя" : null;
            if (reason is null && entry.NextAttemptAt > now)
            {
                return;
            }

            reason ??= await RefusalAsync(trade, risk, now, cancellationToken);
            if (reason is not null)
            {
                await GiveUpAsync(book, entry, feed, reason, now, cancellationToken);
                return;
            }

            await SendEntryAsync(book, entry, feed, now, cancellationToken);
            return;
        }

        if (entry.Status == TradeOrderStatus.Sent && late && trade.Numbers.Entered == 0)
        {
            // Taken and not filled yet: the exchange is asked about the order and the fills on every tick, and past CloseWait
            // without fills the trade opens by the snapshot of its position, so it is not left unled.
            DateTimeOffset since = _unfilled.TryGetValue(trade.Id, out DateTimeOffset seen) ? seen : _unfilled[trade.Id] = now;
            if (await trading.OrderAsync(feed.Credentials, trade.Symbol, entry.LinkId, cancellationToken) is { } update)
            {
                await HandleAsync(feed, update, MessageSource.Rest, cancellationToken);
            }

            await ReconcileAsync(feed, cancellationToken);
            if (now - since >= options.CloseWait && await trades.FindAsync(trade.Id, cancellationToken) is { State: TradeState.Pending, Numbers.Entered: 0 }
                                                 && (await trading.PositionsAsync(feed.Credentials, trade.Symbol, cancellationToken)).FirstOrDefault(position => position.OneWay && position.Size > 0 && position.Side == trade.Side) is { AveragePrice: { } average } held)
            {
                await trades.ChangeAsync(trade.Id, _worker, changed =>
                {
                    if (changed.Trade.State != TradeState.Pending || changed.Trade.Numbers.Entered > 0)
                    {
                        return false;
                    }

                    changed.Fills.Add(new TradeFill(TradeResult.SnapshotId(trade.Id), trade.Id, trade.Side, average, held.Size, 0m, FillKind.Entry, null, now));
                    changed.Trade.Apply(changed.Fills);
                    changed.Put(changed.Orders.Single(order => order.Number == 1) with { Status = TradeOrderStatus.Filled });
                    return true;
                }, null, cancellationToken);
                logger.LogWarning("Trade {Trade} on {Symbol} opens by the snapshot of its position ({Size} at {Average}): its fills did not come within {Wait}.", trade.Id, trade.Symbol, held.Size, average, options.CloseWait);
            }
        }
        else
        {
            _unfilled.Remove(trade.Id);
        }
    }

    /// <summary>
    ///     A trade that closes with no close order going and something held (review of the application, findings 3 and N3):
    ///     a close the exchange cancelled with a part filled gets a close of the rest at once; one told filled while the trade
    ///     still holds gets it when the position of the pair, read by REST, is still there.
    /// </summary>
    private async Task RestAsync(TradeBook book, Feed feed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        TradeOrder? last = book.Orders.Where(order => order.Purpose == TradeOrderPurpose.Close).MaxBy(order => order.Number);
        bool alive = false;
        if (last is { Status: TradeOrderStatus.Filled } && now - _restChecked.GetValueOrDefault(trade.Id) >= options.PollInterval)
        {
            _restChecked[trade.Id] = now;
            alive = (await trading.PositionsAsync(feed.Credentials, trade.Symbol, cancellationToken)).Any(position => position.OneWay && position.Size > 0 && position.Side == trade.Side);
        }

        if (last is { Status: TradeOrderStatus.Cancelled } || alive)
        {
            await trades.ChangeAsync(trade.Id, _worker, changed => TradeEventHandler.AddRest(changed, now, alive), null, cancellationToken);
        }
    }

    // ------------------------------------------------------------------ an add to the position

    /// <summary>
    ///     The add to the position of a trade (change add-to-trade, design.md, decisions 3 to 5; spec idea-trades «Добавка на
    ///     бирже»). An add that ended is settled first: a filled one counts the stop and the plan of the trade anew from the new
    ///     mean price, one that did not fill gives its sum back. An add waiting to go is given up under the ban, past the wait
    ///     for the entry of the risk module from its writing and when a check by the price now fails; otherwise it goes as a
    ///     market order of the side of the trade with its own number, without a stop or a target and without the leverage, which
    ///     stays from the entry. A sent add without an answer past the wait is asked about. A trade that closes gives its adds
    ///     waiting up. The trade as it is now.
    /// </summary>
    // A failure of the adds is logged and the pass of the trade goes on (review of the main session): the end by time, the
    // emergency stop and a moved stop never wait for an add.
    private async Task<TradeBook> GuardedAddsAsync(TradeBook book, Feed feed, TradeHalt ban, TradeSettings risk, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            return await AddsAsync(book, feed, ban, risk, now, cancellationToken);
        }
        catch (Exception exception) when (exception is not LeaseLostException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "The adds of trade {Trade} on {Symbol} failed on this pass.", book.Trade.Id, book.Trade.Symbol);
            return await trades.ChangeAsync(book.Trade.Id, _worker, _ => false, null, cancellationToken) ?? book;
        }
    }

    private async Task<TradeBook> AddsAsync(TradeBook book, Feed feed, TradeHalt ban, TradeSettings risk, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (TradeOrder ended in book.Orders.Where(order => order is { Purpose: TradeOrderPurpose.Add, AddSettled: false } && order.Status is TradeOrderStatus.Filled or TradeOrderStatus.Cancelled or TradeOrderStatus.Rejected).ToList())
        {
            book = await SettleAddAsync(book, ended, feed, risk, now, cancellationToken);
        }

        Trade trade = book.Trade;
        if (book.Orders.FirstOrDefault(order => order is { Purpose: TradeOrderPurpose.Add, Status: TradeOrderStatus.Pending }) is { } add)
        {
            bool late = now - add.CreatedAt >= risk.EntryWait;
            string? reason = trade.State != TradeState.Open ? "сделка закрывается" : ban.Halted ? "стоп-кран" : late ? "добавка не ушла вовремя" : null;
            if (reason is null && add.NextAttemptAt > now)
            {
                return book;
            }

            reason ??= await AddRefusalAsync(trade, add, risk, now, cancellationToken);
            if (reason is not null)
            {
                await GiveUpAddAsync(book, add, feed, reason, now, cancellationToken);
            }
            else
            {
                await SendAddAsync(book, add, feed, now, cancellationToken);
            }

            return await trades.ChangeAsync(trade.Id, _worker, _ => false, null, cancellationToken) ?? book;
        }

        if (book.Orders.FirstOrDefault(order => order is { Purpose: TradeOrderPurpose.Add, Status: TradeOrderStatus.Sent }) is { } sent && now - sent.CreatedAt >= risk.EntryWait
            && now - _addsAsked.GetValueOrDefault(trade.Id) >= options.PollInterval)
        {
            // Taken and not ended within the wait: the exchange is asked about the order and the fills. The snapshot of the
            // position never fills an add: the position may hold more for another reason.
            _addsAsked[trade.Id] = now;
            if (await trading.OrderAsync(feed.Credentials, trade.Symbol, sent.LinkId, cancellationToken) is { } update)
            {
                await HandleAsync(feed, update, MessageSource.Rest, cancellationToken);
            }

            await ReconcileAsync(feed, cancellationToken);
            return await trades.ChangeAsync(trade.Id, _worker, _ => false, null, cancellationToken) ?? book;
        }

        return book;
    }

    /// <summary>
    ///     Why an add about to be sent no longer goes, by the price of Bybit now and the settings of the risk module now (spec
    ///     idea-trades «Проверки добавки»): the end of the trade is nearer than the margin, the price passed the stop or the
    ///     target of the trade, the price went from the price of the click of the add in the way of the trade by more than
    ///     <see cref="TradingSettings.EntryDrift" />, or the stop after the add is not nearer than half the way to the
    ///     liquidation from the price now. Null when it goes.
    /// </summary>
    private async Task<string?> AddRefusalAsync(Trade trade, TradeOrder add, TradeSettings risk, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (trade.Until is { } until && until - now < risk.ExpiryMargin)
        {
            return "до срока сделки меньше запаса";
        }

        if (await market.PriceAsync(trade.Symbol, cancellationToken) is not { } price || price <= 0)
        {
            return "цена пары неизвестна";
        }

        int sign = (int)trade.Side;
        if ((price - trade.ActiveStop) * sign <= 0)
        {
            return $"цена {TradeTexts.Price(price)} прошла стоп сделки {TradeTexts.Price(trade.ActiveStop)}";
        }

        if (trade.Target is { } target && (price - target) * sign >= 0)
        {
            return $"цена {TradeTexts.Price(price)} прошла цель сделки {TradeTexts.Price(target)}";
        }

        decimal click = add.ClickPrice ?? price;
        decimal drift = (price - click) * sign / click;
        if (drift > options.EntryDrift)
        {
            return $"цена {TradeTexts.Price(price)} ушла от цены клика добавки {TradeTexts.Price(click)} в сторону сделки на {TradeTexts.Price(decimal.Round(drift * 100, 2))} % — больше допуска {TradeTexts.Price(options.EntryDrift * 100)} %";
        }

        // The stop after the add, from the mean price it would give; without the rules of the pair the stop of the trade now.
        decimal stop = trade.Stop;
        if (await market.RulesAsync(trade.Symbol, cancellationToken) is { } rules && trade.Numbers.EntryPrice is { } before)
        {
            decimal held = trade.Numbers.Held;
            decimal average = (held * before + add.Quantity * price) / (held + add.Quantity);
            stop = trade.AfterAdd(average, risk.MaxLossPercent, rules.TickSize).Stop;
        }

        decimal distance = Math.Abs(price - stop) / price;
        return distance >= 1m / (2 * trade.Leverage) ? $"стоп {TradeTexts.Price(stop)} от цены {TradeTexts.Price(price)} не ближе половины пути до ликвидации" : null;
    }

    /// <summary>
    ///     Gives an add up with the reason; the trade stays as it is. An add that was tried may be at the exchange though its
    ///     answer was lost: the exchange is asked first — the order by its number and its fills — and an add found there is led
    ///     on as sent.
    /// </summary>
    private async Task GiveUpAddAsync(TradeBook book, TradeOrder add, Feed feed, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        if (add.Attempts > 0)
        {
            ExchangeOrderUpdate? found = await trading.OrderAsync(feed.Credentials, trade.Symbol, add.LinkId, cancellationToken);
            bool filled = (await trading.FillsAsync(feed.Credentials, add.CreatedAt - Overlap, cancellationToken)).Any(fill => fill.OrderLinkId == add.LinkId);
            // The history of the exchange may lag behind its position (review of the main session): a position of the side of
            // the trade grown by the add means the add went.
            bool held = (await trading.PositionsAsync(feed.Credentials, trade.Symbol, cancellationToken))
                .Any(position => position.OneWay && position.Side == trade.Side && position.Size >= trade.Numbers.Held + add.Quantity);
            if (found is not null || filled || held)
            {
                logger.LogWarning("The add {Order} of trade {Trade} was at Bybit after all ({Reason} not applied): it is led on.", add.LinkId, trade.Id, reason);
                await trades.ChangeAsync(trade.Id, _worker, changed =>
                {
                    if (changed.Orders.FirstOrDefault(order => order.Number == add.Number) is not { Status: TradeOrderStatus.Pending } current)
                    {
                        return false;
                    }

                    changed.Put(current with { Status = TradeOrderStatus.Sent, ExchangeOrderId = found?.OrderId });
                    return true;
                }, null, cancellationToken);
                if (found is not null)
                {
                    await HandleAsync(feed, found, MessageSource.Rest, cancellationToken);
                }

                await ReconcileAsync(feed, cancellationToken);
                return;
            }
        }

        await trades.ChangeAsync(trade.Id, _worker, changed =>
        {
            if (changed.Orders.FirstOrDefault(order => order.Number == add.Number) is not { Status: TradeOrderStatus.Pending } current)
            {
                return false;
            }

            changed.Put(current with { Status = TradeOrderStatus.Cancelled, Refusal = reason, AddSettled = true });
            changed.Trade.AddDropped(current.Amount ?? 0m);
            return true;
        }, null, cancellationToken);
        logger.LogWarning("The add {Order} of trade {Trade} on {Symbol} is cancelled: {Reason}.", add.LinkId, trade.Id, trade.Symbol, reason);
    }

    private async Task SendAddAsync(TradeBook book, TradeOrder add, Feed feed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        // The attempt is written before the send: an add that may have gone is never cancelled without asking the exchange.
        int attempts = add.Attempts + 1;
        // The owner may have closed the trade, or the emergency stop come, after this pass read it: then the add does not go.
        TradeBook? written = await trades.ChangeAsync(trade.Id, _worker, changed =>
        {
            if (changed.Trade.State != TradeState.Open || changed.Orders.FirstOrDefault(order => order.Number == add.Number) is not { Status: TradeOrderStatus.Pending } current)
            {
                return false;
            }

            changed.Put(current with { Attempts = attempts, NextAttemptAt = now + Backoff(attempts) });
            return true;
        }, null, cancellationToken);
        if (written is null)
        {
            return;
        }

        var order = new ExchangeOrderRequest(trade.Symbol, trade.Side, add.Quantity, add.LinkId, null, null, false);
        logger.LogInformation("Trade {Trade}: the add {Order} goes to Bybit, {Side} {Quantity} {Symbol} for {Amount} USDT.", trade.Id, add.LinkId, trade.Side, add.Quantity, trade.Symbol, add.Amount);
        ExchangeAnswer answer = await trading.PlaceOrderAsync(feed.Credentials, order, cancellationToken);
        await AnsweredAsync(trade, add, answer, now, null, cancellationToken, counted: true);
        if (answer.Kind == ExchangeAnswerKind.Duplicate)
        {
            // Taken before, its answer lost: its fills are read now.
            await ReconcileAsync(feed, cancellationToken);
        }
    }

    /// <summary>
    ///     Settles an add that ended (change add-to-trade, design.md, decisions 4, 5 and 7). One that did not fill gives its sum
    ///     back. A filled one — whole, or the part the exchange filled — makes the mean price of the entry the base of the limit
    ///     of the loss when it is on the side of the profit, counts the stop from it, and counts the plan anew from the new
    ///     mean price; a stop that moved goes to Bybit as one counted by a new limit. Without the rules of the pair it waits for
    ///     the next pass. A stop moved to the breakeven that moved to the new one goes to Bybit at once.
    /// </summary>
    private async Task<TradeBook> SettleAddAsync(TradeBook book, TradeOrder add, Feed feed, TradeSettings risk, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        if (add.Status != TradeOrderStatus.Filled || trade.State != TradeState.Open)
        {
            return await trades.ChangeAsync(trade.Id, _worker, changed =>
            {
                if (changed.Orders.FirstOrDefault(order => order.Number == add.Number) is not { AddSettled: false } current)
                {
                    return false;
                }

                // Not filled, or filled in part on a trade that closes: the sum its fills do not hold goes back.
                changed.Trade.AddDropped(current.AddUnfilledAmount);
                changed.Put(current with { AddSettled = true });
                return true;
            }, null, cancellationToken) ?? book;
        }

        if (!AddEnded(trade, add, now))
        {
            // Its fills are late: they are read from the exchange before the add is settled with a part.
            if (_addFills.TryGetValue(trade.Id, out (int Number, decimal Filled, DateTimeOffset Since) seen) && now - seen.Since >= options.CloseWait
                && now - _addsAsked.GetValueOrDefault(trade.Id) >= options.PollInterval)
            {
                _addsAsked[trade.Id] = now;
                await ReconcileAsync(feed, cancellationToken);
                _addFillsRead.Add(trade.Id);
                return await trades.ChangeAsync(trade.Id, _worker, _ => false, null, cancellationToken) ?? book;
            }

            return book;
        }

        if (await market.RulesAsync(trade.Symbol, cancellationToken) is not { } rules)
        {
            logger.LogWarning("Trade {Trade} on {Symbol}: the rules of the pair are not known, its stop and plan after the add {Order} are counted on a later pass.", trade.Id, trade.Symbol, add.LinkId);
            return book;
        }

        decimal? last = null;
        if (trade.BreakevenStop is not null)
        {
            try
            {
                last = await market.PriceAsync(trade.Symbol, cancellationToken);
            }
            catch (ExchangeUnavailableException exception)
            {
                logger.LogWarning(exception, "Bybit did not give the price of {Symbol}: the last price of the stream is taken for the breakeven of trade {Trade}.", trade.Symbol, trade.Id);
            }

            last ??= _lasts.TryGetValue(trade.Symbol, out decimal seen) ? seen : null;
        }

        decimal before = trade.Stop;
        TradeBook? changed = await trades.ChangeAsync(trade.Id, _worker, current =>
        {
            if (current.Orders.FirstOrDefault(order => order.Number == add.Number) is not { AddSettled: false, Status: TradeOrderStatus.Filled } order)
            {
                return false;
            }

            current.Put(order with { AddSettled = true });
            // Filled in part: the sum of the part not filled goes back (design.md, «Решения при реализации», 7).
            current.Trade.AddDropped(order.AddUnfilledAmount);

            if (current.Trade.State != TradeState.Open || current.Trade.Numbers.EntryPrice is not { } average)
            {
                return true;
            }

            current.Trade.Added(average, rules.TickSize, risk.MaxLossPercent);
            TradeAddPlan.Apply(current, rules, last, now);
            return true;
        }, null, cancellationToken);
        if (changed is null)
        {
            return book;
        }

        Trade settled = changed.Trade;
        logger.LogInformation("Trade {Trade} on {Symbol}: the add {Order} filled, the mean price is {Average}, the base of the limit {Base}, the stop {Before} -> {Stop} ({Source}).",
            trade.Id, trade.Symbol, add.LinkId, settled.Numbers.EntryPrice, settled.LimitBase, before, settled.Stop, settled.StopSource);
        if (settled is { BreakevenStop: { } breakeven, BreakevenAt: null } && feed.Mode != FeedMode.Opening)
        {
            ExchangeAnswer answer = await trading.SetStopAsync(feed.Credentials, settled.Symbol, breakeven, cancellationToken);
            await _handler.StopAnsweredAsync(_worker, new StopRequest(settled.Id, settled.Symbol, breakeven), answer.Taken, answer.Reason, cancellationToken);
            changed = await trades.ChangeAsync(trade.Id, _worker, _ => false, null, cancellationToken) ?? changed;
        }

        return changed;
    }

    /// <summary>
    ///     Why an entry about to be sent no longer goes, by the price of Bybit now and the settings of the risk module now: the
    ///     end of the idea is nearer than the margin, the price passed the stop or the target of the trade, the price went from
    ///     the price of the click in the way of the trade by more than <see cref="TradingSettings.EntryDrift" /> — the limit of
    ///     the loss is counted from the price of the click (design.md, decision 8), so the loss at the stop stays within the
    ///     limit plus the drift —, or the stop is not nearer than half the way to the liquidation from the price now. Null when
    ///     it goes.
    /// </summary>
    private async Task<string?> RefusalAsync(Trade trade, TradeSettings risk, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // A trade by hand without an end has no end to be near (change add-manual-trades, design.md, decision 4).
        if (trade.Until is { } until && until - now < risk.ExpiryMargin)
        {
            // A trade by hand has no idea: its own end is near (review of change add-manual-trades).
            return trade.Manual ? "до срока сделки меньше запаса" : "до срока идеи меньше запаса";
        }

        if (await market.PriceAsync(trade.Symbol, cancellationToken) is not { } price || price <= 0)
        {
            return "цена пары неизвестна";
        }

        int sign = (int)trade.Side;
        if ((price - trade.Stop) * sign <= 0)
        {
            return $"цена {TradeTexts.Price(price)} прошла стоп сделки {TradeTexts.Price(trade.Stop)}";
        }

        if (trade.Target is { } target && (price - target) * sign >= 0)
        {
            return $"цена {TradeTexts.Price(price)} прошла цель сделки {TradeTexts.Price(target)}";
        }

        decimal drift = (price - trade.ClickPrice) * sign / trade.ClickPrice;
        if (drift > options.EntryDrift)
        {
            return $"цена {TradeTexts.Price(price)} ушла от цены клика {TradeTexts.Price(trade.ClickPrice)} в сторону сделки на {TradeTexts.Price(decimal.Round(drift * 100, 2))} % — больше допуска {TradeTexts.Price(options.EntryDrift * 100)} %";
        }

        decimal distance = Math.Abs(price - trade.Stop) / price;
        return distance >= 1m / (2 * trade.Leverage) ? $"стоп {TradeTexts.Price(trade.Stop)} от цены {TradeTexts.Price(price)} не ближе половины пути до ликвидации" : null;
    }

    /// <summary>
    ///     Gives an entry up with the reason. An entry that was tried may be at the exchange though its answer was lost: the
    ///     exchange is asked first — the order by its number, the fills of the order and the position of the pair, as the
    ///     history of orders may lag — and an entry found there is sent, its trade opens by its fills and is led on.
    /// </summary>
    private async Task GiveUpAsync(TradeBook book, TradeOrder entry, Feed feed, string reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        if (entry.Attempts > 0)
        {
            ExchangeOrderUpdate? found = await trading.OrderAsync(feed.Credentials, trade.Symbol, entry.LinkId, cancellationToken);
            bool filled = (await trading.FillsAsync(feed.Credentials, trade.CreatedAt - Overlap, cancellationToken)).Any(fill => fill.OrderLinkId == entry.LinkId);
            bool held = (await trading.PositionsAsync(feed.Credentials, trade.Symbol, cancellationToken)).Any(position => position.OneWay && position.Size > 0 && position.Side == trade.Side);
            if (found is not null || filled || held)
            {
                logger.LogWarning("The entry {Order} of trade {Trade} was at Bybit after all ({Reason} not applied): the trade is led on.", entry.LinkId, trade.Id, reason);
                await trades.ChangeAsync(trade.Id, _worker, changed =>
                {
                    changed.Put(changed.Orders.Single(order => order.Number == 1) with { Status = TradeOrderStatus.Sent, ExchangeOrderId = found?.OrderId });
                    return true;
                }, null, cancellationToken);
                if (found is not null)
                {
                    await HandleAsync(feed, found, MessageSource.Rest, cancellationToken);
                }

                await ReconcileAsync(feed, cancellationToken);
                return;
            }
        }

        await trades.ChangeAsync(trade.Id, _worker, changed =>
        {
            if (changed.Trade.State != TradeState.Pending)
            {
                return false;
            }

            changed.Put(changed.Orders.Single(order => order.Number == 1) with { Status = TradeOrderStatus.Cancelled });
            changed.Trade.Cancel(reason == "вход не ушёл вовремя" || reason == "стоп-кран" ? reason : $"вход отменён: {reason}", now);
            return true;
        }, null, cancellationToken);
        logger.LogWarning("Trade {Trade} on {Symbol} is cancelled: {Reason}.", trade.Id, trade.Symbol, reason);
    }

    private async Task SendEntryAsync(TradeBook book, TradeOrder entry, Feed feed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        ExchangeAnswer leverage = await trading.SetLeverageAsync(feed.Credentials, trade.Symbol, trade.Leverage, cancellationToken);
        if (!leverage.Taken)
        {
            await AnsweredAsync(trade, entry, leverage, now, "плечо", cancellationToken);
            return;
        }

        // The attempt is written before the send: an entry that may have gone is never cancelled without asking the exchange.
        int attempts = entry.Attempts + 1;
        await trades.ChangeAsync(trade.Id, _worker, changed =>
        {
            changed.Put(changed.Orders.Single(order => order.Number == entry.Number) with { Attempts = attempts, NextAttemptAt = now + Backoff(attempts) });
            return true;
        }, null, cancellationToken);
        var order = new ExchangeOrderRequest(trade.Symbol, trade.Side, entry.Quantity, entry.LinkId, trade.Stop, trade.Target, false);
        logger.LogInformation("Trade {Trade}: the entry {Order} goes to Bybit, {Side} {Quantity} {Symbol}, stop {Stop}, target {Target}.", trade.Id, entry.LinkId, trade.Side, entry.Quantity, trade.Symbol, trade.Stop, trade.Target);
        ExchangeAnswer answer = await trading.PlaceOrderAsync(feed.Credentials, order, cancellationToken);
        await AnsweredAsync(trade, entry, answer, now, null, cancellationToken, counted: true);
        if (answer.Kind == ExchangeAnswerKind.Duplicate)
        {
            // Taken before, its answer lost: its fills are read now rather than at the end of the wait.
            await ReconcileAsync(feed, cancellationToken);
        }
    }

    private async Task CloseAsync(TradeBook book, TradeOrder close, Feed feed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        // The orders of the levels go before the close (design.md, decision 7); one the exchange did not answer about is
        // cancelled after it by the settle of the tick.
        await CancelLevelsAsync(book, feed.Credentials, cancellationToken, "снят перед закрытием по рынку");
        decimal quantity = trade.Numbers.Held > 0 ? trade.Numbers.Held : close.Quantity;
        var order = new ExchangeOrderRequest(trade.Symbol, trade.Side == TradeSide.Long ? TradeSide.Short : TradeSide.Long, quantity, close.LinkId, null, null, true);
        logger.LogInformation("Trade {Trade}: the close {Order} goes to Bybit ({Reason}), {Quantity} {Symbol}.", trade.Id, close.LinkId, close.Reason, quantity, trade.Symbol);
        ExchangeAnswer answer = await trading.PlaceOrderAsync(feed.Credentials, order, cancellationToken);
        await AnsweredAsync(trade, close, answer, now, null, cancellationToken);
    }

    // An answer of the table of design.md, decision 4.
    // An attempt written before the send (counted) is not counted again.
    private async Task AnsweredAsync(Trade trade, TradeOrder order, ExchangeAnswer answer, DateTimeOffset now, string? step, CancellationToken cancellationToken, bool counted = false)
    {
        await trades.ChangeAsync(trade.Id, _worker, book =>
        {
            if (book.Orders.FirstOrDefault(found => found.Number == order.Number) is not { } current)
            {
                return false;
            }

            int attempts = counted ? current.Attempts : current.Attempts + 1;
            switch (answer.Kind)
            {
                case ExchangeAnswerKind.Accepted or ExchangeAnswerKind.Duplicate when current.Status == TradeOrderStatus.Pending:
                    book.Put(current with { Status = TradeOrderStatus.Sent, ExchangeOrderId = answer.OrderId ?? current.ExchangeOrderId, Attempts = attempts, Refusal = null });
                    return true;
                case ExchangeAnswerKind.Temporary or ExchangeAnswerKind.Unchanged:
                    book.Put(current with { Attempts = attempts, NextAttemptAt = now + Backoff(attempts), Refusal = answer.Reason });
                    logger.LogWarning("Bybit did not take {Order} of trade {Trade} for now ({Attempts}): {Reason}", current.LinkId, trade.Id, attempts, answer.Reason);
                    return true;
                case ExchangeAnswerKind.Refused:
                    string reason = step is null ? $"Bybit: {answer.Reason}" : $"Bybit не принял {step}: {answer.Reason}";
                    book.Put(current with { Status = TradeOrderStatus.Rejected, Attempts = attempts, Refusal = reason });
                    if (current.Purpose == TradeOrderPurpose.Entry && book.Trade.State == TradeState.Pending)
                    {
                        book.Trade.Cancel(reason, now);
                    }
                    else if (current.Purpose == TradeOrderPurpose.Close && book.Trade.State == TradeState.Closing)
                    {
                        book.Trade.CloseRefused(reason);
                    }

                    logger.LogWarning("Bybit refused {Order} of trade {Trade}: {Reason}", current.LinkId, trade.Id, reason);
                    return true;
                default:
                    return false;
            }
        }, null, cancellationToken);
    }

    // An empty position without its closing fills for longer than CloseWait: the fills are read again, and without them the
    // trade closes by the result Bybit counted, «на бирже».
    private async Task FlatAsync(TradeBook book, Feed feed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        if (trade.FlatSince is not { } flat || now - flat < options.CloseWait)
        {
            return;
        }

        IReadOnlyList<ExchangeFill> fills = await trading.FillsAsync(feed.Credentials, trade.CreatedAt - Overlap, cancellationToken);
        foreach (ExchangeFill fill in fills.Where(fill => fill.Symbol == trade.Symbol).OrderBy(fill => fill.Time))
        {
            await HandleAsync(feed, fill, MessageSource.Rest, cancellationToken);
        }

        if (await trades.FindAsync(trade.Id, cancellationToken) is not { State: TradeState.Open or TradeState.Closing, FlatSince: not null })
        {
            return;
        }

        // One empty snapshot is not enough: the position of the pair is read again, and a position still there stays led.
        if ((await trading.PositionsAsync(feed.Credentials, trade.Symbol, cancellationToken)).Any(position => position.OneWay && position.Size > 0))
        {
            logger.LogWarning("Trade {Trade} on {Symbol}: the exchange showed no position, and REST shows one: the trade is led on.", trade.Id, trade.Symbol);
            await trades.ChangeAsync(trade.Id, _worker, changed =>
            {
                changed.Trade.FlatSince = null;
                return true;
            }, null, cancellationToken);
            return;
        }

        ExchangeClosedResult? closed = await trading.ClosedAsync(feed.Credentials, trade.Symbol, trade.OpenedAt ?? trade.CreatedAt, cancellationToken);
        await trades.ChangeAsync(trade.Id, _worker, changed =>
        {
            if (changed.Trade.State is not (TradeState.Open or TradeState.Closing))
            {
                return false;
            }

            changed.Trade.Close(TradeCloseReason.Exchange, closed?.ClosedAt ?? now, closed?.Result ?? changed.Trade.Numbers.Result);
            // The orders of the levels stay: they may be at the exchange, and the settle of the tick cancels them there.
            foreach (TradeOrder order in changed.Orders.Where(order => order.Purpose != TradeOrderPurpose.Milestone && order.Status is TradeOrderStatus.Pending or TradeOrderStatus.Sent).ToList())
            {
                changed.Put(order with { Status = TradeOrderStatus.Cancelled, AddSettled = true });
                changed.Trade.AddDropped(order.AddUnfilledAmount);
            }

            return true;
        }, null, cancellationToken);
        logger.LogWarning("Trade {Trade} on {Symbol} closed without its fills, by the closed result of Bybit: {Result} USDT", trade.Id, trade.Symbol, closed?.Result);
    }

    // ------------------------------------------------------------------ the protection of the profit

    /// <summary>
    ///     The plan of an open trade once its entry ended (design.md, decisions 5 and 6): the orders of the levels are written
    ///     once — a level not placed with its reason —, the ones not sent yet go, then the trailing stop. A refusal of the
    ///     exchange is kept with the order or the trade and is not tried again; no answer is tried again on a later tick.
    /// </summary>
    private async Task PlanAsync(TradeBook book, Feed feed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        bool retrying = _trailingRetries.TryGetValue(trade.Id, out Retry? retry) && retry.At > now;
        bool levels = trade.Plan.Levels.Count > 0 && !book.Orders.Any(order => order.Purpose == TradeOrderPurpose.Milestone);
        bool pending = book.Orders.Any(order => order is { Purpose: TradeOrderPurpose.Milestone, Status: TradeOrderStatus.Pending, CancelRequested: false } && order.NextAttemptAt <= now);
        bool trailing = trade.Plan.Trailing && trade.Trailing == TrailingState.None && !retrying;
        bool withdrawn = book.Orders.Any(Withdrawn);
        bool clearing = trade.Trailing == TrailingState.Clearing && !retrying;
        if (!levels && !pending && !trailing && !withdrawn && !clearing || !EntryEnded(book, now))
        {
            return;
        }

        IReadOnlyList<TradeOrder> orders = book.Orders;
        if (withdrawn)
        {
            // The owner changed the plan (change edit-trade-stop-and-plan, design.md, decision 7): the orders taken out of it
            // are cancelled first, and no new one goes until every one is, so the orders never sell more than the position.
            if (!await CancelLevelsAsync(book, feed.Credentials, cancellationToken, "снят: план изменён", Withdrawn))
            {
                return;
            }

            // An order filled before it was cancelled stays a filled level: the fills are read again.
            book = await trades.ChangeAsync(trade.Id, _worker, _ => false, null, cancellationToken) ?? book;
            orders = book.Orders;
        }

        if (clearing)
        {
            await ClearTrailingAsync(book, feed, now, cancellationToken);
        }

        if (await PricingAsync(trade, cancellationToken) is not { } prices)
        {
            return;
        }
        if (levels)
        {
            // Every row before any send: an order that may have gone is never lost.
            TradeBook? written = await trades.ChangeAsync(trade.Id, _worker, changed =>
            {
                if (changed.Trade.State != TradeState.Open || changed.Orders.Any(order => order.Purpose == TradeOrderPurpose.Milestone))
                {
                    return false;
                }

                foreach (ProfitLevelPrice level in prices.Levels)
                {
                    changed.Put(new TradeOrder(
                        trade.Id,
                        changed.NextNumber,
                        TradeOrderPurpose.Milestone,
                        TradeCloseReason.Milestone,
                        level.Quantity,
                        level.Skip is null ? TradeOrderStatus.Pending : TradeOrderStatus.Rejected,
                        0,
                        now,
                        null,
                        level.Skip,
                        now,
                        level.Price,
                        level.Number));
                }

                return true;
            }, null, cancellationToken);
            orders = written?.Orders ?? orders;
            logger.LogInformation("Trade {Trade} on {Symbol}: the levels of its plan are written ({Levels}).", trade.Id, trade.Symbol, prices.Levels.Count);
        }

        TradeSide exit = trade.Side == TradeSide.Long ? TradeSide.Short : TradeSide.Long;
        // What the orders of the levels standing sell, and those placed on this pass after them.
        decimal standing = orders.Where(order => order is { Purpose: TradeOrderPurpose.Milestone, Status: TradeOrderStatus.Sent, CancelRequested: false }).Sum(order => order.Quantity);
        foreach (TradeOrder level in orders.Where(order => order is { Purpose: TradeOrderPurpose.Milestone, Status: TradeOrderStatus.Pending, CancelRequested: false } && order.NextAttemptAt <= now).ToList())
        {
            // A level that would sell more than is left — one taken away filled before it was cancelled — is not placed
            // (spec trade-profit-protection «Рубеж исполнился при смене»).
            if (standing + level.Quantity > book.Trade.Numbers.Held)
            {
                await trades.ChangeAsync(trade.Id, _worker, changed =>
                {
                    if (changed.Orders.FirstOrDefault(order => order.Number == level.Number) is not { Status: TradeOrderStatus.Pending } current)
                    {
                        return false;
                    }

                    changed.Put(current with { Status = TradeOrderStatus.Rejected, Refusal = "доля больше остатка" });
                    return true;
                }, null, cancellationToken);
                logger.LogWarning("Trade {Trade}: the level {Level} would sell {Quantity} of {Held} left; it is not placed.", trade.Id, level.Level, level.Quantity, book.Trade.Numbers.Held);
                continue;
            }

            // The attempt is written before the send (finding 1): an order of a level that may have gone is cancelled at the
            // exchange, not only in the base.
            int attempts = level.Attempts + 1;
            await trades.ChangeAsync(trade.Id, _worker, changed =>
            {
                changed.Put(changed.Orders.Single(order => order.Number == level.Number) with { Attempts = attempts, NextAttemptAt = now + Backoff(attempts) });
                return true;
            }, null, cancellationToken);
            var request = new ExchangeOrderRequest(trade.Symbol, exit, level.Quantity, level.LinkId, null, null, true, level.Price);
            logger.LogInformation("Trade {Trade}: the level {Level} goes to Bybit, {Quantity} {Symbol} at {Price}.", trade.Id, level.Level, level.Quantity, trade.Symbol, level.Price);
            ExchangeAnswer answer = await trading.PlaceOrderAsync(feed.Credentials, request, cancellationToken);
            await AnsweredAsync(trade, level, answer, now, "заявку рубежа", cancellationToken, counted: true);
            standing += level.Quantity;
        }

        if (trailing && prices is { TrailingDistance: { } distance, TrailingActive: { } active })
        {
            ExchangeAnswer answer = await trading.SetTrailingAsync(feed.Credentials, trade.Symbol, distance, active, cancellationToken);
            if (answer.Kind == ExchangeAnswerKind.Temporary)
            {
                int failures = _trailingRetries.TryGetValue(trade.Id, out Retry? before) ? before.Failures + 1 : 1;
                _trailingRetries[trade.Id] = new Retry(now + Backoff(failures), failures);
                logger.LogWarning("Bybit did not answer the trailing stop of trade {Trade}: it goes again in {Pause}. {Reason}", trade.Id, Backoff(failures), answer.Reason);
                return;
            }

            _trailingRetries.Remove(trade.Id);

            await trades.ChangeAsync(trade.Id, _worker, changed =>
            {
                if (changed.Trade.Trailing != TrailingState.None)
                {
                    return false;
                }

                changed.Trade.Trailing = answer.Taken ? TrailingState.Placed : TrailingState.Refused;
                changed.Trade.TrailingRefusal = answer.Taken ? null : $"Bybit: {answer.Reason}";
                return true;
            }, null, cancellationToken);
            logger.LogInformation("Trade {Trade} on {Symbol}: the trailing stop {Distance} after {Active} is {State}.", trade.Id, trade.Symbol, distance, active, answer.Taken ? "placed" : $"refused: {answer.Reason}");
        }
    }

    // An order of a level the owner took out of the plan and not ended yet (change edit-trade-stop-and-plan, design.md,
    // decision 7).
    private static bool Withdrawn(TradeOrder order)
    {
        return order is { Purpose: TradeOrderPurpose.Milestone, CancelRequested: true, Status: TradeOrderStatus.Pending or TradeOrderStatus.Sent };
    }

    /// <summary>
    ///     Takes away the trailing stop the owner took out of the plan of a trade while the exchange holds it (change
    ///     edit-trade-stop-and-plan, design.md, decision 8): taken — none; refused — the trailing stop is kept with the reason;
    ///     no answer — again after a pause that grows.
    /// </summary>
    private async Task ClearTrailingAsync(TradeBook book, Feed feed, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Trade trade = book.Trade;
        ExchangeAnswer answer = await trading.ClearTrailingAsync(feed.Credentials, trade.Symbol, cancellationToken);
        if (answer.Kind == ExchangeAnswerKind.Temporary)
        {
            int failures = _trailingRetries.TryGetValue(trade.Id, out Retry? before) ? before.Failures + 1 : 1;
            _trailingRetries[trade.Id] = new Retry(now + Backoff(failures), failures);
            logger.LogWarning("Bybit did not answer the clear of the trailing stop of trade {Trade}: it goes again in {Pause}. {Reason}", trade.Id, Backoff(failures), answer.Reason);
            return;
        }

        _trailingRetries.Remove(trade.Id);
        await trades.ChangeAsync(trade.Id, _worker, changed =>
        {
            if (changed.Trade.Trailing != TrailingState.Clearing)
            {
                return false;
            }

            changed.Trade.Trailing = answer.Taken ? TrailingState.None : TrailingState.Refused;
            changed.Trade.TrailingRefusal = answer.Taken ? null : $"Bybit не снял трейлинг: {answer.Reason}";
            return true;
        }, null, cancellationToken);
        logger.LogInformation("Trade {Trade} on {Symbol}: the trailing stop is {State}.", trade.Id, trade.Symbol, answer.Taken ? "taken away" : $"not taken away: {answer.Reason}");
    }

    /// <summary>
    ///     The prices of the plan of a trade, counted once from the mean price of its entry, the fee its fills paid and the rules
    ///     of the pair now (design.md, decision 3); null while the exchange does not give the rules.
    /// </summary>
    private async Task<ProfitPlanPricing?> PricingAsync(Trade trade, CancellationToken cancellationToken)
    {
        // A plan the owner changed is counted anew (change edit-trade-stop-and-plan, design.md, decision 7).
        // A filled add moves the mean price and what entered (change add-to-trade, design.md, decision 5): counted anew too.
        if (_pricing.TryGetValue(trade.Id, out (ProfitPlan Plan, decimal Entered, decimal? Entry, ProfitPlanPricing Prices) known)
            && known.Plan == trade.Plan && known.Entered == trade.Numbers.Entered && known.Entry == trade.Numbers.EntryPrice)
        {
            return known.Prices;
        }

        if (trade.Numbers.EntryPrice is not { } entry || await market.RulesAsync(trade.Symbol, cancellationToken) is not { } rules)
        {
            return null;
        }

        TradeFill[] entries = [.. (await trades.FillsAsync(trade.Id, cancellationToken)).Where(fill => fill.Kind == FillKind.Entry)];
        decimal fee = ProfitPlanPrices.EntryFee(entries.Sum(fill => fill.Fee), entries.Sum(fill => fill.Quantity * fill.Price));
        ProfitPlanPricing prices = ProfitPlanPrices.Of(trade.Plan, trade.Side, entry, fee, trade.Target, trade.Numbers.Entered, rules);
        _pricing[trade.Id] = (trade.Plan, trade.Numbers.Entered, trade.Numbers.EntryPrice, prices);
        return prices;
    }

    /// <summary>
    ///     Whether an add told filled can be settled (review of the main session): its fills hold its whole quantity, or — the
    ///     exchange ended it with a part — what they hold has not changed for <see cref="TradingSettings.CloseWait" />. The order
    ///     may be told filled before its fills come.
    /// </summary>
    private bool AddEnded(Trade trade, TradeOrder add, DateTimeOffset now)
    {
        decimal filled = add.Filled ?? 0m;
        if (filled >= add.Quantity)
        {
            _addFills.Remove(trade.Id);
            return true;
        }

        if (!_addFills.TryGetValue(trade.Id, out (int Number, decimal Filled, DateTimeOffset Since) seen) || seen.Number != add.Number || seen.Filled != filled)
        {
            _addFills[trade.Id] = (add.Number, filled, now);
            _addFillsRead.Remove(trade.Id);
            return false;
        }

        // The exchange ended it with a part, or its fills are late: what its fills hold has not changed for the wait, and the
        // fills were read since then (the tick reads them on its next pass), so it is settled with what it got.
        if (now - seen.Since < options.CloseWait)
        {
            return false;
        }

        // The caller reads the fills first, then this settles with what they hold.
        return _addFillsRead.Remove(trade.Id) && filled > 0;
    }

    /// <summary>
    ///     Whether the entry of a trade ended, so its plan may be counted (finding 3): the order is filled and the fills hold its
    ///     whole quantity, or — the exchange ended it with a part — what entered has not changed for
    ///     <see cref="TradingSettings.CloseWait" />. The order may be told filled before its fills come.
    /// </summary>
    private bool EntryEnded(TradeBook book, DateTimeOffset now)
    {
        Trade trade = book.Trade;
        if (book.Orders.FirstOrDefault(order => order.Number == 1) is not { Status: TradeOrderStatus.Filled } || trade.Numbers.Entered <= 0)
        {
            return false;
        }

        if (trade.Numbers.Entered >= trade.Quantity)
        {
            _entries.Remove(trade.Id);
            return true;
        }

        if (!_entries.TryGetValue(trade.Id, out (decimal Entered, DateTimeOffset Since) seen) || seen.Entered != trade.Numbers.Entered)
        {
            _entries[trade.Id] = (trade.Numbers.Entered, now);
            return false;
        }

        return now - seen.Since >= options.CloseWait;
    }

    // The pairs whose last price is checked against a trigger of the breakeven, and the prices of the trades no longer held.
    private void Watch(IReadOnlyList<TradeBook> holding)
    {
        _breakevens.Clear();
        foreach (TradeBook book in holding.Where(book => book.Trade is { State: TradeState.Open, Plan.BreakevenTrigger: not null, BreakevenStop: null, BreakevenAt: null }))
        {
            _breakevens.Add(book.Trade.Symbol);
        }

        foreach (Guid gone in _pricing.Keys.Concat(_breakevenRetries.Keys).Concat(_trailingRetries.Keys).Concat(_entries.Keys).Concat(_addsAsked.Keys).Concat(_addFills.Keys).Where(id => holding.All(book => book.Trade.Id != id)).ToList())
        {
            _pricing.Remove(gone);
            _breakevenRetries.Remove(gone);
            _trailingRetries.Remove(gone);
            _entries.Remove(gone);
            _addsAsked.Remove(gone);
            _addFills.Remove(gone);
            _addFillsRead.Remove(gone);
        }
    }

    /// <summary>
    ///     Moves the stop of the open trades of the pair to the breakeven once the last price passed the trigger (design.md,
    ///     decision 4): the stop of the trade is written first, then sent; a stop on the exchange already as near is left there
    ///     and the move is taken as done. A refusal returns the trade to its first stop, which is on the exchange, and the move is
    ///     tried again when the price passes the trigger again.
    /// </summary>
    private async Task BreakevenAsync(string symbol, decimal last, CancellationToken cancellationToken)
    {
        IReadOnlyList<TradeBook> holding = await trades.HoldingAsync(Exchange.Bybit, cancellationToken);
        foreach (TradeBook book in holding.Where(book => book.Trade is { State: TradeState.Open, Plan.BreakevenTrigger: not null, BreakevenStop: null, BreakevenAt: null } && book.Trade.Symbol == symbol))
        {
            Trade trade = book.Trade;
            DateTimeOffset now = time.GetUtcNow();
            // The stop of the position must be known (review, not checked (b)): an unknown one may be the owner's, nearer than
            // the breakeven, and the move would take it back.
            if (trade.AccountId is not { } account || !_feeds.TryGetValue(account, out Feed? feed) || feed.Mode == FeedMode.Opening
                || !feed.Stops.TryGetValue(symbol, out decimal? placed)
                || !EntryEnded(book, now)
                || await PricingAsync(trade, cancellationToken) is not { BreakevenTrigger: { } trigger, Breakeven: { } breakeven })
            {
                continue;
            }

            int sign = (int)trade.Side;
            if ((last - trigger) * sign < 0)
            {
                // Short of the trigger: a move refused before may go again once the price passes it anew.
                if (_breakevenRetries.TryGetValue(trade.Id, out Retry? waiting))
                {
                    _breakevenRetries[trade.Id] = waiting with { Rearmed = true };
                }

                continue;
            }

            if (_breakevenRetries.TryGetValue(trade.Id, out Retry? retry) && !retry.Rearmed && retry.At > now)
            {
                continue;
            }

            // The stop of the trade nearer than the breakeven — a stop of the idea the owner set on the side of the profit — is
            // as good as a nearer stop on the exchange (change edit-trade-stop-and-plan, design.md, decision 3).
            bool nearer = placed is { } stop && (stop - breakeven) * sign >= 0 || (trade.Stop - breakeven) * sign >= 0;
            TradeBook? moved = await trades.ChangeAsync(trade.Id, _worker, changed =>
            {
                if (changed.Trade is not { State: TradeState.Open, BreakevenStop: null, BreakevenAt: null })
                {
                    return false;
                }

                changed.Trade.BreakevenStop = breakeven;
                changed.Trade.BreakevenAt = nearer ? now : null;
                return true;
            }, null, cancellationToken);
            if (moved is null || moved.Trade.BreakevenStop != breakeven || moved.Trade.BreakevenAt is not null)
            {
                if (nearer && moved is not null)
                {
                    logger.LogInformation("Trade {Trade} on {Symbol}: the price {Last} passed {Trigger}; the stop on Bybit {Stop} is nearer than the breakeven {Breakeven} and stays.", trade.Id, symbol, last, trigger, placed, breakeven);
                }

                continue;
            }

            logger.LogInformation("Trade {Trade} on {Symbol}: the price {Last} passed {Trigger}, the stop goes to the breakeven {Breakeven}.", trade.Id, symbol, last, trigger, breakeven);
            ExchangeAnswer answer = await trading.SetStopAsync(feed.Credentials, symbol, breakeven, cancellationToken);
            await _handler.StopAnsweredAsync(_worker, new StopRequest(trade.Id, symbol, breakeven), answer.Taken, answer.Reason, cancellationToken);
            if (answer.Taken)
            {
                _breakevenRetries.Remove(trade.Id);
            }
            else
            {
                int failures = _breakevenRetries.TryGetValue(trade.Id, out Retry? before) ? before.Failures + 1 : 1;
                _breakevenRetries[trade.Id] = new Retry(now + Backoff(failures), failures);
            }
        }
    }

    /// <summary>
    ///     Cancels the orders of the levels of a trade not ended yet (design.md, decision 7; review of the main session, finding
    ///     1): one never tried is given up in the base; one sent — or tried without an answer, so it may be at the exchange — is
    ///     cancelled at the exchange first, an order the exchange no longer has being a success. One the exchange did not
    ///     answer about or refused to cancel stays, with the refusal, and is tried again after a pause that grows. Returns
    ///     whether every order of a level is ended. <paramref name="reason" /> is kept with an order cancelled.
    /// </summary>
    private async Task<bool> CancelLevelsAsync(TradeBook book, ExchangeCredentials? credentials, CancellationToken cancellationToken, string? reason = null, Func<TradeOrder, bool>? only = null)
    {
        bool all = true;
        DateTimeOffset now = time.GetUtcNow();
        foreach (TradeOrder level in book.Orders.Where(order => order.Purpose == TradeOrderPurpose.Milestone && order.Status is TradeOrderStatus.Pending or TradeOrderStatus.Sent && (only?.Invoke(order) ?? true)).ToList())
        {
            string? refusal = reason ?? level.Refusal;
            if (level.Status == TradeOrderStatus.Sent || level.Attempts > 0)
            {
                if (level.Status == TradeOrderStatus.Sent && level.NextAttemptAt > now && level.Refusal is not null)
                {
                    all = false;
                    continue;
                }

                if (credentials is null)
                {
                    refusal = "аккаунта нет: снимите заявку на Bybit руками";
                }
                else
                {
                    ExchangeAnswer answer = await trading.CancelOrderAsync(credentials, book.Trade.Symbol, level.LinkId, cancellationToken);
                    if (!answer.Taken)
                    {
                        all = false;
                        int attempts = level.Attempts + 1;
                        await trades.ChangeAsync(book.Trade.Id, _worker, changed =>
                        {
                            if (changed.Orders.FirstOrDefault(order => order.Number == level.Number) is not { Status: TradeOrderStatus.Pending or TradeOrderStatus.Sent } current)
                            {
                                return false;
                            }

                            changed.Put(current with
                            {
                                Status = TradeOrderStatus.Sent,
                                Attempts = attempts,
                                NextAttemptAt = now + Backoff(attempts),
                                Refusal = $"Bybit не снял заявку: {answer.Reason ?? "нет ответа"}"
                            });
                            return true;
                        }, null, cancellationToken);
                        logger.LogWarning("Bybit did not cancel the level {Level} ({Order}) of trade {Trade}: {Reason}. It is tried again.", level.Level, level.LinkId, book.Trade.Id, answer.Reason);
                        continue;
                    }
                }
            }

            await trades.ChangeAsync(book.Trade.Id, _worker, changed =>
            {
                if (changed.Orders.FirstOrDefault(order => order.Number == level.Number) is not { } current || !current.CanMoveTo(TradeOrderStatus.Cancelled))
                {
                    return false;
                }

                changed.Put(current with { Status = TradeOrderStatus.Cancelled, Refusal = refusal });
                return true;
            }, null, cancellationToken);
            logger.LogInformation("Trade {Trade}: the level {Level} ({Order}) is cancelled.", book.Trade.Id, level.Level, level.LinkId);
        }

        return all;
    }

    // The orders of the levels of the trades that no longer hold their pairs (design.md, decision 7): closed by the exchange
    // while the bench led them or did not run.
    private async Task SettleAsync(CancellationToken cancellationToken)
    {
        foreach (TradeBook book in await trades.UnsettledAsync(Exchange.Bybit, cancellationToken))
        {
            await Guard(async () => await CancelLevelsAsync(book, await CredentialsAsync(book.Trade.AccountId, cancellationToken), cancellationToken), cancellationToken);
        }
    }

    // The key of an account: of its stream when it has one, otherwise read and decrypted; null once the account is removed.
    private async Task<ExchangeCredentials?> CredentialsAsync(Guid? accountId, CancellationToken cancellationToken)
    {
        if (accountId is not { } id)
        {
            return null;
        }

        if (_feeds.TryGetValue(id, out Feed? feed))
        {
            return feed.Credentials;
        }

        if (await accounts.FindAsync(id, cancellationToken) is not { } account
            || account.Exchange != Exchange.Bybit
            || await accounts.SecretAsync(id, cancellationToken) is not { } secret)
        {
            return null;
        }

        return new ExchangeCredentials(account.BybitKey, protector.Reveal(account.Id, secret));
    }

    // ------------------------------------------------------------------ the prices and the loss of the day

    private async Task PricesAsync(IReadOnlyList<TradeBook> holding, DateTimeOffset now, CancellationToken cancellationToken)
    {
        HashSet<string> wanted = [.. holding.Where(book => book.Trade.State is TradeState.Open or TradeState.Closing or TradeState.Error).Select(book => book.Trade.Symbol)];
        foreach (string symbol in _priceStreams.Keys.Where(symbol => !wanted.Contains(symbol)).ToList())
        {
            await _priceStreams[symbol].DisposeAsync();
            _priceStreams.Remove(symbol);
            _marks.Remove(symbol);
            _lasts.Remove(symbol);
        }

        foreach (string symbol in wanted.Where(symbol => !_priceStreams.ContainsKey(symbol)))
        {
            try
            {
                _priceStreams[symbol] = await prices.OpenAsync(
                    symbol,
                    prices => _inbox.Writer.TryWrite(new Ticker(prices)),
                    state => _inbox.Writer.TryWrite(new PricesChanged(state)),
                    cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "The stream of the prices of {Symbol} did not open: the prices are read by REST.", symbol);
                _pricesLive = false;
            }
        }

        if (wanted.Count > 0 && (!_pricesLive || wanted.Any(symbol => !_marks.ContainsKey(symbol))) && now - _pricesPolled >= options.PollInterval)
        {
            _pricesPolled = now;
            IReadOnlyDictionary<string, decimal> marks;
            try
            {
                marks = await market.MarksAsync(wanted, cancellationToken);
            }
            catch (Exception) when (!_pricesLive && !cancellationToken.IsCancellationRequested)
            {
                // Neither the stream nor REST gives the prices: a mark kept from before is not the price now, and the loss of
                // the day counts by the results of the positions Bybit told.
                foreach (string symbol in wanted)
                {
                    _marks.Remove(symbol);
                }

                throw;
            }

            foreach ((string symbol, decimal price) in marks)
            {
                _marks[symbol] = price;
            }
        }
    }

    private async Task DayAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        IReadOnlyList<TradeBook> holding = await trades.HoldingAsync(Exchange.Bybit, cancellationToken);
        var unrealised = new Dictionary<Guid, decimal>();
        foreach (TradeBook book in holding.Where(book => book.Trade.Numbers.Held > 0))
        {
            Trade trade = book.Trade;
            Feed? feed = trade.AccountId is { } id ? _feeds.GetValueOrDefault(id) : null;
            if (feed is { Mode: FeedMode.Poll } && feed.Unrealised.TryGetValue(trade.Symbol, out decimal polled))
            {
                unrealised[trade.Id] = polled;
            }
            else if (_marks.TryGetValue(trade.Symbol, out decimal mark))
            {
                unrealised[trade.Id] = trade.Numbers.Unrealised(trade.Side, mark);
            }
            else if (feed is not null && feed.Unrealised.TryGetValue(trade.Symbol, out decimal told))
            {
                // No mark price: the result of the position Bybit told last.
                unrealised[trade.Id] = told;
            }
        }

        // A trade still without any price counts with the result written last; one never counted counts nought.
        IEnumerable<decimal> counted = unrealised.Values.Concat(holding.Where(book => book.Trade.Numbers.Held > 0 && !unrealised.ContainsKey(book.Trade.Id)).Select(book => book.Trade.Unrealised ?? 0m));

        TradeSettings risk = await settings.GetAsync(Exchange.Bybit, cancellationToken);
        TradeHalt ban = await halt.GetAsync(Exchange.Bybit, cancellationToken);
        if (unrealised.Count > 0 && now - _marked >= options.MarkInterval)
        {
            _marked = now;
            await trades.MarkAsync(_worker, unrealised, now, cancellationToken);
        }

        if (ban.Halted || risk.MaxDayLoss is not { } limit)
        {
            return;
        }

        (IReadOnlyList<(DateTimeOffset ClosedAt, decimal Result)> closed, _) = await trades.DayAsync(Exchange.Bybit, DayLoss.Start(now, ban.LiftedAt), cancellationToken);
        var day = DayLoss.Count(closed, counted, now, ban.LiftedAt);
        if (day.Loss >= limit && await halt.HaltAsync(Exchange.Bybit, _worker, decimal.Round(day.Loss, 2), limit, now, cancellationToken))
        {
            logger.LogWarning("The emergency stop went off: the loss of the day {Loss} USDT reached {Limit} USDT. Every trade closes by the market.", decimal.Round(day.Loss, 2), limit);
        }
    }

    // ------------------------------------------------------------------ the end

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
        foreach (IExchangeSubscription subscription in _priceStreams.Values)
        {
            await subscription.DisposeAsync();
        }

        _priceStreams.Clear();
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
                logger.LogWarning(exception, "The stream of account {Account} did not close well.", feed.Account.Name);
            }
        }

        _feeds.Clear();
        try
        {
            await ClosePricesAsync();
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "The streams of the prices did not close well.");
        }
    }

    private enum FeedMode
    {
        Opening,
        Stream,
        Poll
    }

    /// <summary>
    ///     An account the trader leads: its key — the secret stays in memory while the account has trades —, its stream, how it
    ///     is read now, the cursor of its fills, the results of its positions from the last poll, and the times of its reads.
    /// </summary>
    private sealed class Feed(ExchangeAccount account, ExchangeCredentials credentials)
    {
        public ExchangeAccount Account { get; } = account;

        public ExchangeCredentials Credentials { get; } = credentials;

        public SubscriptionBox? Box { get; set; }

        public IExchangeSubscription? Subscription => Box?.Value;

        public FeedMode Mode { get; set; } = FeedMode.Opening;

        /// <summary>
        ///     Whether the stream is open and its connection lives.
        /// </summary>
        public bool StreamLive { get; set; }

        public DateTimeOffset? Cursor { get; set; }

        public Dictionary<string, decimal> Unrealised { get; } = new Dictionary<string, decimal>(StringComparer.Ordinal);

        /// <summary>
        ///     The stop of the position of each pair Bybit told last; null for none.
        /// </summary>
        public Dictionary<string, decimal?> Stops { get; } = new Dictionary<string, decimal?>(StringComparer.Ordinal);

        /// <summary>
        ///     The mark price of the position of each pair Bybit told last.
        /// </summary>
        public Dictionary<string, decimal> Marks { get; } = new Dictionary<string, decimal>(StringComparer.Ordinal);

        public DateTimeOffset Polled { get; set; } = DateTimeOffset.MinValue;

        public DateTimeOffset Reconciled { get; set; } = DateTimeOffset.MinValue;

        public DateTimeOffset Checked { get; set; } = DateTimeOffset.MinValue;

        public DateTimeOffset ReopenAt { get; set; } = DateTimeOffset.MinValue;

        public int Reopens { get; set; }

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

    private sealed record Ticker(ExchangeTicker Prices) : Signal;

    private sealed record PricesChanged(ExchangeStreamState State) : Signal;

    /// <summary>
    ///     When a write the exchange refused or did not answer may go again, how many failed in a row, and whether the price came
    ///     back short of its trigger since.
    /// </summary>
    private sealed record Retry(DateTimeOffset At, int Failures, bool Rearmed = false);
}
