using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

using Google.Protobuf.WellKnownTypes;

using Grpc.Core;
using Grpc.Net.Client;

using Microsoft.Extensions.Logging;

using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Ports.MarketData.Feed;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Infrastructure.Clients.MarketData.Protos;

using Exchange = ProfitFox.Infrastructure.Clients.MarketData.Protos.Exchange;

namespace ProfitFox.Infrastructure.Clients.MarketData;

/// <summary>
///     The live feeds over the <c>Subscribe</c> of the four feeds of the market-data service (change add-ideas-and-market,
///     design.md, decision 2; spec market-live-feed). It subscribes to Bybit and keeps only the pairs of the catalog of
///     linear USDT perpetuals, read again every <see cref="MarketFeedSettings.CatalogRefresh" />. What comes is written to a
///     bounded queue of its own: a slow reader stops the reading, and a stream the service cuts off for it is subscribed
///     again from its last item. After <c>UNAVAILABLE</c>,
///     <c>RESOURCE_EXHAUSTED</c> or a break it subscribes again from a little before the last item it got; a break longer
///     than the service catches up is told as a <see cref="FeedGap" />, once for a break. Whatever else breaks a feed — but
///     a cancellation — is written to the journal, and the feed subscribes again after the pause of a retry; an item it
///     cannot read is written to the journal and left out (task 18.7). A stream of minutes that tells nothing for longer than
///     <see cref="MarketFeedSettings.FeedSilence" /> while the feed waits for it is broken off with a warning and subscribed
///     again as after a break (task 24.1). A new subscription of minutes after a break is told before the first minute it
///     replays as a <see cref="FeedResubscribed" /> (task 26.2).
///     <para>
///         With the shares on (change add-moex-shares, design.md, decision 8), a second subscription of minutes of
///         <c>EXCHANGE_TINVEST</c>, with its own watchdog, keeps the shares of the set of shares: only the minutes of the main
///         session of the trading calendar pass, their turnover is the estimate of the market-data service — volume × (high +
///         low + close) / 3 — and its silence counts only inside the main session. Its holes and its new subscriptions are told
///         under <see cref="FeedNames.ShareMinutes" />; the set of shares comes with the pairs in <see cref="MarketPairs" />.
///     </para>
///     <para>
///         Second round of add-moex-shares, findings 4, 6 and 7: the pairs never wait for the shares. The set of shares and
///         the calendar are read by a task of their own once the feeds of pairs run; until both are read the shares are not
///         subscribed, and the reads are tried again every <see cref="MarketFeedSettings.ShareRetry" />. A subscription that
///         starts late starts from the moment the feed was asked for. A closed minute of a day the calendar does not know is not
///         told and does not move the feed on: once the calendar, read again every
///         <see cref="MarketFeedSettings.ShareRetry" />, knows that day, the shares subscribe again from the first such minute.
///         A change of the terms of a share — its name, lot, step of the price or flag of a short — is a change of the set.
///     </para>
///     <para>
///         Third round, finding N3: the first minute not told is remembered for each unknown day apart, so a day the calendar
///         never learns does not keep the next one from being caught up; once such a minute is older than the service catches
///         up (<see cref="MarketFeedSettings.CatchUp" />) its day is given up with one warning.
///     </para>
/// </summary>
public sealed class GrpcMarketFeed(
    GrpcChannel channel,
    IInstrumentCatalog catalog,
    TimeProvider time,
    MarketFeedSettings settings,
    ILogger? logger = null,
    ITradingCalendarProvider? calendars = null,
    bool shares = false) : IMarketFeed
{
    public const string Minutes = FeedNames.Minutes;

    public const string ShareMinutes = FeedNames.ShareMinutes;
    public const string Payments = "funding-payments";
    public const string Rates = "funding-rates";
    public const string OpenInterest = "open-interest";

    private readonly CandleFeed.CandleFeedClient _candles = new CandleFeed.CandleFeedClient(channel);
    private readonly FundingPaymentFeed.FundingPaymentFeedClient _payments = new FundingPaymentFeed.FundingPaymentFeedClient(channel);
    private readonly FundingRateFeed.FundingRateFeedClient _rates = new FundingRateFeed.FundingRateFeedClient(channel);
    private readonly OpenInterestFeed.OpenInterestFeedClient _openInterest = new OpenInterestFeed.OpenInterestFeedClient(channel);

    public async IAsyncEnumerable<MarketEvent> Subscribe(MarketSubscription subscription, [EnumeratorCancellation] CancellationToken cancellation)
    {
        // A bounded queue (task 18.12): a reader that is slow stops the reading of the streams instead of piling them up.
        var queue = Channel.CreateBounded<MarketEvent>(new BoundedChannelOptions(Math.Max(1, settings.QueueCapacity))
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var pairs = new PairsView();
        var shareView = new PairsView();
        // One writer of the sets at a time: the pairs and the shares are read by tasks of their own.
        using var told = new SemaphoreSlim(1, 1);
        await RefreshPairs(pairs, shareView, told, queue.Writer, stop.Token);
        List<Task> feeds =
        [
            Pairs(pairs, shareView, told, queue.Writer, stop.Token),
            Feed(
                Minutes,
                subscription,
                settings.Overlap,
                settings.FeedSilence > TimeSpan.Zero ? settings.FeedSilence : null,
                tellResubscription: true,
                (since, token) => _candles.Subscribe(
                    new SubscribeRequest { Exchanges = { Exchange.Bybit }, Since = Stamp(since), Forming = subscription.Forming },
                    cancellationToken: token),
                candle => candle.Closed ? candle.OpenTime.ToDateTimeOffset() : null,
                candle => Minute(pairs, candle),
                queue.Writer,
                stop.Token)
        ];
        if (shares && calendars is not null)
        {
            // The shares (change add-moex-shares): their set, their calendar and their minutes, apart from the pairs.
            feeds.Add(Shares(subscription, pairs, shareView, told, queue.Writer, stop.Token));
        }

        if (!subscription.MinutesOnly)
        {
            feeds.Add(Feed(
                Payments,
                subscription,
                settings.PaymentOverlap,
                silence: null,
                tellResubscription: false,
                (since, token) => _payments.Subscribe(new SubscribeFundingPaymentRequest { Since = Stamp(since) }, cancellationToken: token),
                payment => payment.Time.ToDateTimeOffset(),
                payment => Point(pairs, LivePointKind.FundingPayment, payment.InstrumentId, payment.Time, payment.FundingRate),
                queue.Writer,
                stop.Token));
            feeds.Add(Feed(
                Rates,
                subscription,
                settings.Overlap,
                silence: null,
                tellResubscription: false,
                (since, token) => _rates.Subscribe(new SubscribeFundingRateRequest { Since = Stamp(since) }, cancellationToken: token),
                rate => rate.Time.ToDateTimeOffset(),
                rate => Point(pairs, LivePointKind.FundingRate, rate.InstrumentId, rate.Time, rate.FundingRate),
                queue.Writer,
                stop.Token));
            feeds.Add(Feed(
                OpenInterest,
                subscription,
                settings.Overlap,
                silence: null,
                tellResubscription: false,
                (since, token) => _openInterest.Subscribe(new SubscribeOpenInterestRequest { Since = Stamp(since) }, cancellationToken: token),
                point => point.Time.ToDateTimeOffset(),
                point => Point(pairs, LivePointKind.OpenInterest, point.InstrumentId, point.Time, point.OpenInterest),
                queue.Writer,
                stop.Token));
        }

        try
        {
            while (await queue.Reader.WaitToReadAsync(cancellation))
            {
                while (queue.Reader.TryRead(out MarketEvent? item))
                {
                    yield return item;
                }
            }
        }
        finally
        {
            await stop.CancelAsync();
            try
            {
                await Task.WhenAll(feeds);
            }
            catch (Exception exception) when (exception is OperationCanceledException or RpcException { StatusCode: StatusCode.Cancelled })
            {
                // The feeds stop with the subscription: a call cancelled by the client ends with CANCELLED.
            }
        }
    }

    // One feed: subscribed again after every break and the pause of a retry, from a little before the last item, or from
    // the limit of the catch-up with a hole told when the break was longer — one hole for a break, however many tries it
    // takes. With a <paramref name="silence" />, a call that waits for its next item longer than that is broken off as a
    // break (task 24.1); the time it waits for the reader is not counted. With <paramref name="tellResubscription" />, a new
    // subscription after a break is told before its first item (task 26.2): the minutes it replays are a catch-up. Only the
    // feed of minutes tells it — the candles are built from the minutes alone.
    private async Task Feed<T>(
        string name,
        MarketSubscription subscription,
        TimeSpan overlap,
        TimeSpan? silence,
        bool tellResubscription,
        Func<DateTimeOffset?, CancellationToken, AsyncServerStreamingCall<T>> open,
        Func<T, DateTimeOffset?> timeOf,
        Func<T, MarketEvent?> map,
        ChannelWriter<MarketEvent> queue,
        CancellationToken cancellation,
        Func<DateTimeOffset, DateTimeOffset?>? watched = null,
        Rewind? rewind = null)
    {
        DateTimeOffset? start = subscription.Since;
        DateTimeOffset? last = null;
        bool holeTold = false;
        bool first = true;
        bool subscribed = false;
        while (!cancellation.IsCancellationRequested)
        {
            DateTimeOffset limit = time.GetUtcNow() - settings.CatchUp + TimeSpan.FromMinutes(1);
            if (first && start is null && subscription.WholeDay)
            {
                // The whole day the service holds, counted now: the start has no hole to tell.
                start = limit;
            }

            first = false;
            DateTimeOffset? asked = start;
            if (asked is { } from && from < limit)
            {
                if (!holeTold)
                {
                    await queue.WriteAsync(new FeedGap(name, from, limit), cancellation);
                    holeTold = true;
                }

                asked = limit;
            }

            bool tell = tellResubscription && subscribed;
            subscribed = true;
            using Watchdog? watchdog = silence is { } most ? new Watchdog(time, most, cancellation, watched) : null;
            using CancellationTokenSource? rewound = rewind is null ? null : CancellationTokenSource.CreateLinkedTokenSource(watchdog?.Token ?? cancellation, rewind.Token);
            try
            {
                CancellationToken token = rewound?.Token ?? watchdog?.Token ?? cancellation;
                using AsyncServerStreamingCall<T> call = open(asked, token);
                while (await Next(call.ResponseStream, watchdog, token))
                {
                    T item = call.ResponseStream.Current;
                    if (timeOf(item) is { } at && (last is null || at > last))
                    {
                        last = at;
                    }

                    holeTold = false;
                    if (Map(name, map, item) is { } mapped)
                    {
                        if (tell)
                        {
                            await queue.WriteAsync(new FeedResubscribed(name, asked), cancellation);
                            tell = false;
                        }

                        await queue.WriteAsync(mapped, cancellation);
                    }
                }
            }
            catch (Exception) when (watchdog is { Silent: { } silent } && !cancellation.IsCancellationRequested)
            {
                // The stream told nothing for longer than the limit, without an error: a half-open connection or a service
                // that hangs. It is broken off and subscribed again below, as after a break.
                DateTimeOffset? again = last is { } newest ? newest - overlap : asked;
                logger?.LogWarning(
                    "The feed {Feed} told nothing for {Silence}; it is broken off and subscribes again from {Since}.",
                    name,
                    silent.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture),
                    again?.ToString("O", CultureInfo.InvariantCulture) ?? "now");
            }
            catch (Exception) when (rewind is { Fired: true } && !cancellation.IsCancellationRequested)
            {
                // The calendar now knows the day of minutes the feed could not tell (second round, finding 6): subscribed
                // again at once from the first of them, or from a little before the last minute told, whichever is earlier.
                DateTimeOffset? again = last is { } newest ? newest - overlap : asked;
                if (rewind.Rearm() is { } missed && (again is null || missed < again))
                {
                    again = missed;
                }

                logger?.LogInformation(
                    "The feed {Feed} subscribes again from {Since}: the trading calendar now knows the day of minutes it could not tell.",
                    name,
                    again?.ToString("O", CultureInfo.InvariantCulture) ?? "now");
                start = again;
                continue;
            }
            catch (RpcException exception) when (exception.StatusCode == StatusCode.InvalidArgument && asked is not null && !cancellation.IsCancellationRequested)
            {
                // The clock of the service runs ahead of ours: catch up from where it still holds, after the pause.
                DateTimeOffset holds = time.GetUtcNow() - settings.CatchUp + TimeSpan.FromMinutes(5);
                if (asked < holds && !holeTold)
                {
                    await queue.WriteAsync(new FeedGap(name, asked.Value, holds), cancellation);
                    holeTold = true;
                }

                logger?.LogWarning("The feed {Feed} refused since {Since:O}: {Detail}; it subscribes again from {Holds:O}.", name, asked, exception.Status.Detail, holds);
                start = holds;
                await Pause(cancellation);
                continue;
            }
            catch (Exception exception) when (!cancellation.IsCancellationRequested)
            {
                // UNAVAILABLE, RESOURCE_EXHAUSTED, a break or anything else: written down, and subscribed again below.
                if (exception is not (RpcException or IOException or HttpRequestException))
                {
                    logger?.LogError(exception, "The feed {Feed} failed; it subscribes again.", name);
                }
                else
                {
                    logger?.LogInformation("The feed {Feed} broke off ({Reason}); it subscribes again.", name, exception.Message);
                }
            }
            catch (Exception) when (cancellation.IsCancellationRequested)
            {
                return;
            }

            start = last is { } got ? got - overlap : asked;
            await Pause(cancellation);
        }
    }

    // The next item of a stream. Only a wait for the stream is watched: an item it had already given is no silence, and
    // neither is the time the feed waits for its reader between the items.
    private static async Task<bool> Next<T>(IAsyncStreamReader<T> stream, Watchdog? watchdog, CancellationToken cancellation)
    {
        Task<bool> next = stream.MoveNext(cancellation);
        if (watchdog is null || next.IsCompleted)
        {
            return await next;
        }

        watchdog.Waiting();
        try
        {
            return await next;
        }
        finally
        {
            watchdog.Heard();
        }
    }

    // An item the feed cannot read is left out, and the journal says so.
    private MarketEvent? Map<T>(string name, Func<T, MarketEvent?> map, T item)
    {
        try
        {
            return map(item);
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or ArgumentException)
        {
            logger?.LogWarning(exception, "The feed {Feed} sent an item it cannot read, and it is left out: {Item}", name, item);
            return null;
        }
    }

    private async Task Pause(CancellationToken cancellation)
    {
        if (settings.RetryDelay > TimeSpan.Zero)
        {
            await Task.Delay(settings.RetryDelay, time, cancellation);
        }
    }

    // The catalog of pairs read again every hour; a change is told.
    private async Task Pairs(PairsView pairs, PairsView shareView, SemaphoreSlim told, ChannelWriter<MarketEvent> queue, CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            await Task.Delay(settings.CatalogRefresh, time, cancellation);
            try
            {
                await RefreshPairs(pairs, shareView, told, queue, cancellation);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The catalog did not answer: the pairs stay as they were until the next reading.
            }
        }
    }

    private async Task RefreshPairs(PairsView pairs, PairsView shareView, SemaphoreSlim told, ChannelWriter<MarketEvent> queue, CancellationToken cancellation)
    {
        IReadOnlyList<Instrument> listed = await catalog.LinearUsdtPerpetuals(cancellation);
        await Tell(() => pairs.Set(listed) is not null, pairs, shareView, told, queue, cancellation);
    }

    // The sets told when one of them changed, one writer at a time: each event carries both as they are now.
    private static async Task Tell(Func<bool> change, PairsView pairs, PairsView shareView, SemaphoreSlim told, ChannelWriter<MarketEvent> queue, CancellationToken cancellation)
    {
        await told.WaitAsync(cancellation);
        try
        {
            if (change())
            {
                await queue.WriteAsync(new MarketPairs(pairs.Kept) { Shares = shareView.Kept }, cancellation);
            }
        }
        finally
        {
            told.Release();
        }
    }

    // The shares (second round, findings 4 and 6): their set and calendar are read until both are, then their minutes are
    // subscribed — from the moment the feed was asked for when that took a retry — while the calendar is read again every
    // retry (the client keeps it an hour once it knows today) and the set every refresh of the catalog. Whatever fails here
    // is the shares' own: the pairs neither wait for it nor break.
    private async Task Shares(MarketSubscription subscription, PairsView pairs, PairsView shareView, SemaphoreSlim told, ChannelWriter<MarketEvent> queue, CancellationToken cancellation)
    {
        DateTimeOffset begun = time.GetUtcNow();
        var calendar = new CalendarView();
        var state = new ShareReads();
        var rewind = new Rewind(calendar);
        bool late = false;
        while (!await ReadShares(state, calendar, pairs, shareView, told, queue, cancellation))
        {
            late = true;
            await Task.Delay(settings.ShareRetry, time, cancellation);
        }

        MarketSubscription from = late && subscription.Since is null && !subscription.WholeDay ? subscription with { Since = begun } : subscription;
        Task minutes = Feed(
            ShareMinutes,
            from,
            settings.Overlap,
            settings.FeedSilence > TimeSpan.Zero ? settings.FeedSilence : null,
            tellResubscription: true,
            (since, token) => _candles.Subscribe(
                new SubscribeRequest { Exchanges = { Exchange.Tinvest }, Since = Stamp(since), Forming = subscription.Forming },
                cancellationToken: token),
            candle => candle.Closed && calendar.Current.Knows(TradingCalendar.DayOf(candle.OpenTime.ToDateTimeOffset())) ? candle.OpenTime.ToDateTimeOffset() : null,
            candle => ShareMinute(shareView, calendar.Current, rewind, candle),
            queue,
            cancellation,
            watched: moment => calendar.Current.Contains(moment) ? calendar.Current.SessionOf(TradingCalendar.DayOf(moment))!.Start : null,
            rewind: rewind);
        Task reads = KeepShares(state, calendar, rewind, pairs, shareView, told, queue, cancellation);
        await Task.WhenAll(minutes, reads);
    }

    private async Task KeepShares(ShareReads state, CalendarView calendar, Rewind rewind, PairsView pairs, PairsView shareView, SemaphoreSlim told, ChannelWriter<MarketEvent> queue, CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            await Task.Delay(settings.ShareRetry, time, cancellation);
            await ReadShares(state, calendar, pairs, shareView, told, queue, cancellation);
            // Third round, finding N3: a day the calendar still does not know when its first minute is older than the service
            // catches up cannot be caught up any more; it is given up with one warning and blocks nothing meanwhile.
            foreach (DateTimeOffset lost in rewind.Settle(time.GetUtcNow(), settings.CatchUp))
            {
                logger?.LogWarning(
                    "The minutes of shares of {Day:yyyy-MM-dd} from {Minute:O} on are given up: the trading calendar has not learned that day in {Age}, and the service no longer holds them.",
                    TradingCalendar.DayOf(lost),
                    lost,
                    settings.CatchUp);
            }
        }
    }

    // One round of the reads of the shares: the calendar every time, the set when it was never read or a refresh of the catalog
    // has passed. True once both have been read.
    private async Task<bool> ReadShares(ShareReads state, CalendarView calendar, PairsView pairs, PairsView shareView, SemaphoreSlim told, ChannelWriter<MarketEvent> queue, CancellationToken cancellation)
    {
        try
        {
            calendar.Current = await calendars!.Get(Domain.ValueObjects.MarketData.Enums.Exchange.TInvest, cancellation);
            state.Calendar = true;
            state.CalendarFails = false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellation.IsCancellationRequested)
        {
            if (!state.CalendarFails)
            {
                logger?.LogWarning(exception, "The trading schedule of the shares was not read; it is read again in {Retry}.", settings.ShareRetry);
            }

            state.CalendarFails = true;
        }

        DateTimeOffset now = time.GetUtcNow();
        if (state.CatalogAt is not { } read || now - read >= settings.CatalogRefresh)
        {
            try
            {
                IReadOnlyList<Instrument> listed = await catalog.Shares([.. pairs.Kept.Select(pair => pair.Symbol)], cancellation);
                state.CatalogAt = now;
                state.CatalogFails = false;
                await Tell(() => shareView.Set(listed) is not null, pairs, shareView, told, queue, cancellation);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellation.IsCancellationRequested)
            {
                if (!state.CatalogFails)
                {
                    logger?.LogWarning(exception, "The set of shares was not read; the shares stay as they were, and it is read again in {Retry}.", settings.ShareRetry);
                }

                state.CatalogFails = true;
            }
        }

        return state.Calendar && state.CatalogAt is not null;
    }

    // A minute of a share (change add-moex-shares): only one opened in the main session of a day the calendar knows, with the
    // turnover the market-data service estimates when the feed does not tell one.
    private static LiveMinute? ShareMinute(PairsView shareView, TradingCalendar calendar, Rewind rewind, CandleUpdate candle)
    {
        if (candle.Exchange != Exchange.Tinvest || shareView.Symbol(candle.InstrumentId) is not { } ticker)
        {
            return null;
        }

        var open = candle.OpenTime.ToDateTimeOffset();
        if (!calendar.Knows(TradingCalendar.DayOf(open)))
        {
            // A day the calendar does not know yet: the minute is not told now, and the shares subscribe again from it once
            // the calendar knows the day (second round, finding 6).
            if (candle.Closed)
            {
                rewind.Missed(open);
            }

            return null;
        }

        if (!calendar.Contains(open))
        {
            return null;
        }

        decimal high = Parse(candle.High);
        decimal low = Parse(candle.Low);
        decimal close = Parse(candle.Close);
        decimal volume = Parse(candle.Volume);
        return new LiveMinute(
            ticker,
            candle.OpenTime.ToDateTimeOffset(),
            Parse(candle.Open),
            high,
            low,
            close,
            volume,
            candle.HasTurnover ? Parse(candle.Turnover) : ShareTurnover(volume, high, low, close),
            candle.Closed,
            candle.HasBuyVolume ? Parse(candle.BuyVolume) : null);
    }

    /// <summary>
    ///     The turnover of a minute of a share as the market-data service estimates it (design.md, decision 8): the volume
    ///     times the typical price (high + low + close) / 3.
    /// </summary>
    public static decimal ShareTurnover(decimal volume, decimal high, decimal low, decimal close)
    {
        return volume * (high + low + close) / 3;
    }

    private static LiveMinute? Minute(PairsView pairs, CandleUpdate candle)
    {
        if (candle.Exchange != Exchange.Bybit || pairs.Symbol(candle.InstrumentId) is not { } symbol)
        {
            return null;
        }

        decimal close = Parse(candle.Close);
        decimal volume = Parse(candle.Volume);
        return new LiveMinute(
            symbol,
            candle.OpenTime.ToDateTimeOffset(),
            Parse(candle.Open),
            Parse(candle.High),
            Parse(candle.Low),
            close,
            volume,
            candle.HasTurnover ? Parse(candle.Turnover) : volume * close,
            candle.Closed,
            candle.HasBuyVolume ? Parse(candle.BuyVolume) : null);
    }

    private static LivePoint? Point(PairsView pairs, LivePointKind kind, string instrument, Timestamp time, string value)
    {
        return pairs.Symbol(instrument) is { } symbol ? new LivePoint(kind, symbol, time.ToDateTimeOffset(), Parse(value)) : null;
    }

    private static Timestamp? Stamp(DateTimeOffset? since)
    {
        return since is { } moment ? Timestamp.FromDateTimeOffset(moment) : null;
    }

    private static decimal Parse(string text)
    {
        return decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    // The watchdog of one call (task 24.1): once the call waited for its next item longer than the limit, its token is
    // cancelled and <see cref="Silent" /> tells how long it waited. One timer for the call, set when a wait starts.
    private sealed class Watchdog : IDisposable
    {
        private const long NotWaiting = long.MaxValue;
        private readonly TimeProvider _time;
        private readonly TimeSpan _limit;
        private readonly CancellationTokenSource _stop;
        private readonly ITimer _timer;
        private readonly Func<DateTimeOffset, DateTimeOffset?>? _watched;
        private long _since = NotWaiting;
        private long _silent = -1;

        // With watched, only the time it tells is watched: the start of the watched part of time a moment is in, null when
        // the moment is not watched (the minutes of shares outside the main session, change add-moex-shares).
        public Watchdog(TimeProvider time, TimeSpan limit, CancellationToken cancellation, Func<DateTimeOffset, DateTimeOffset?>? watched = null)
        {
            _time = time;
            _limit = limit;
            _watched = watched;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            _timer = time.CreateTimer(_ => Check(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        public CancellationToken Token => _stop.Token;

        // How long the call waited when it was broken off; null while it was not.
        public TimeSpan? Silent => Interlocked.Read(ref _silent) is >= 0 and var ticks ? TimeSpan.FromTicks(ticks) : null;

        public void Waiting()
        {
            Interlocked.Exchange(ref _since, _time.GetUtcNow().UtcTicks);
            _timer.Change(_limit, Timeout.InfiniteTimeSpan);
        }

        public void Heard()
        {
            Interlocked.Exchange(ref _since, NotWaiting);
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        public void Dispose()
        {
            _timer.Dispose();
            _stop.Dispose();
        }

        // The timer of a former wait may come late: the wait of now is measured from its own start.
        private void Check()
        {
            long since = Interlocked.Read(ref _since);
            if (since == NotWaiting)
            {
                return;
            }

            DateTimeOffset now = _time.GetUtcNow();
            var from = new DateTimeOffset(since, TimeSpan.Zero);
            if (_watched is not null)
            {
                if (_watched(now) is not { } watchedFrom)
                {
                    _timer.Change(_limit, Timeout.InfiniteTimeSpan);
                    return;
                }

                from = watchedFrom > from ? watchedFrom : from;
            }

            TimeSpan waited = now - from;
            if (waited < _limit)
            {
                _timer.Change(_limit - waited, Timeout.InfiniteTimeSpan);
                return;
            }

            Interlocked.Exchange(ref _silent, waited.Ticks);
            try
            {
                _stop.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The call ended meanwhile.
            }
        }
    }

    // What the reads of the shares have got so far: whether a calendar was ever read, when the set was read last, and whether
    // each fails now (a failure is written once until a read succeeds).
    private sealed class ShareReads
    {
        public bool Calendar { get; set; }

        public bool CalendarFails { get; set; }

        public DateTimeOffset? CatalogAt { get; set; }

        public bool CatalogFails { get; set; }
    }

    // The minutes the feed of shares could not tell for a day the calendar did not know (second round, finding 6): the first
    // of them is kept, and once the calendar knows its day the call is cancelled to subscribe again from it. The first minute
    // is kept for each unknown day apart (third round, finding N3): a day the calendar never learns does not keep the next
    // one from being caught up, and it is given up once its minute is older than the service catches up.
    private sealed class Rewind(CalendarView calendar)
    {
        // How many days given up are remembered, so that their minutes told again are not remembered again.
        private const int GivenUpKept = 16;

        private readonly Lock _gate = new();
        private readonly SortedDictionary<DateOnly, DateTimeOffset> _pending = [];
        private readonly SortedSet<DateOnly> _givenUp = [];
        private CancellationTokenSource _call = new CancellationTokenSource();

        // The token of the next call: cancelled when the feed should subscribe again.
        public CancellationToken Token
        {
            get
            {
                lock (_gate)
                {
                    return _call.Token;
                }
            }
        }

        public bool Fired
        {
            get
            {
                lock (_gate)
                {
                    return _call.IsCancellationRequested;
                }
            }
        }

        public void Missed(DateTimeOffset minute)
        {
            DateOnly day = TradingCalendar.DayOf(minute);
            lock (_gate)
            {
                if (!_givenUp.Contains(day) && !(_pending.TryGetValue(day, out DateTimeOffset first) && first <= minute))
                {
                    _pending[day] = minute;
                }
            }
        }

        // What the calendar read again means for the minutes remembered: the call is cancelled when it knows the day of one,
        // and the days it still does not know whose first minute is older than <paramref name="age" /> are given up — their
        // first minutes are returned, once.
        public IReadOnlyList<DateTimeOffset> Settle(DateTimeOffset now, TimeSpan age)
        {
            TradingCalendar known = calendar.Current;
            lock (_gate)
            {
                List<DateTimeOffset> lost = [.. _pending.Where(missed => !known.Knows(missed.Key) && now - missed.Value > age).Select(missed => missed.Value)];
                foreach (DateTimeOffset minute in lost)
                {
                    DateOnly day = TradingCalendar.DayOf(minute);
                    _pending.Remove(day);
                    _givenUp.Add(day);
                    while (_givenUp.Count > GivenUpKept)
                    {
                        _givenUp.Remove(_givenUp.Min);
                    }
                }

                if (_pending.Keys.Any(known.Knows) && !_call.IsCancellationRequested)
                {
                    _call.Cancel();
                }

                return lost;
            }
        }

        // The first minute missed of the days the calendar knows now, cleared, with a new token for the next call; the
        // minutes of the days it still does not know stay remembered.
        public DateTimeOffset? Rearm()
        {
            TradingCalendar known = calendar.Current;
            lock (_gate)
            {
                DateOnly[] days = [.. _pending.Keys.Where(known.Knows)];
                DateTimeOffset? missed = days.Length > 0 ? days.Min(day => _pending[day]) : null;
                foreach (DateOnly day in days)
                {
                    _pending.Remove(day);
                }

                if (_call.IsCancellationRequested)
                {
                    _call.Dispose();
                    _call = new CancellationTokenSource();
                }

                return missed;
            }
        }
    }

    // The trading calendar of the shares the feed of their minutes reads, replaced when it is read again.
    private sealed class CalendarView
    {
        private volatile TradingCalendar _current = new TradingCalendar([]);

        public TradingCalendar Current
        {
            get => _current;
            set => _current = value;
        }
    }

    // The pairs by the id of the catalog, read by the feeds while the catalog task replaces them. A pair left out of one
    // answer of the catalog is kept; it is dropped when the next answer leaves it out too (task 18.8): one answer without a
    // pair does not exclude its open ideas.
    private sealed class PairsView
    {
        private volatile Dictionary<string, string> _symbols = new Dictionary<string, string>(StringComparer.Ordinal);
        private List<Instrument> _kept = [];
        private HashSet<string> _missedOnce = new HashSet<string>(StringComparer.Ordinal);
        private bool _read;

        public IReadOnlyList<Instrument> Kept => _kept;

        public string? Symbol(string instrument)
        {
            return _symbols.GetValueOrDefault(instrument);
        }

        // The pairs kept after this answer, when they changed; null when they did not. A pair whose kind changed is a change
        // too (change add-instrument-kind-filter, spec market-overview «Вид пары», scenario «Тип сменился»), and so is a share
        // whose terms changed (second round of add-moex-shares, finding 7): every field of the instrument counts.
        public IReadOnlyList<Instrument>? Set(IReadOnlyList<Instrument> listed)
        {
            var ids = new HashSet<string>(listed.Select(pair => pair.Id), StringComparer.Ordinal);
            List<Instrument> missed = _read ? [.. _kept.Where(pair => !ids.Contains(pair.Id) && !_missedOnce.Contains(pair.Id))] : [];
            List<Instrument> kept = [.. listed, .. missed];
            _missedOnce = new HashSet<string>(missed.Select(pair => pair.Id), StringComparer.Ordinal);
            _read = true;
            var symbols = kept.ToDictionary(pair => pair.Id, pair => pair.Symbol, StringComparer.Ordinal);
            var before = _kept.ToDictionary(pair => pair.Id, StringComparer.Ordinal);
            bool changed = symbols.Count != _symbols.Count
                || symbols.Any(pair => _symbols.GetValueOrDefault(pair.Key) != pair.Value)
                || kept.Any(pair => before.TryGetValue(pair.Id, out Instrument? was) && was != pair);
            _symbols = symbols;
            _kept = kept;
            return changed ? kept : null;
        }
    }
}
