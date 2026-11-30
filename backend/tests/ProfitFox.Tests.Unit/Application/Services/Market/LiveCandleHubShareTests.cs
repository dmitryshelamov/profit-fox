using System.Runtime.CompilerServices;
using System.Threading.Channels;

using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Ports.MarketData.Feed;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Tests.Unit.Application.Services.Ideas;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Unit.Application.Services.Market;

/// <summary>
///     Change add-moex-shares, task 8.3: spec market-overview «Живая свеча акции» — the live candle of a share in the window of
///     its main session, seeded in the morning from the last minute of the session before, closed with the session and none
///     after it.
/// </summary>
public sealed class LiveCandleHubShareTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);

    private static readonly TradingCalendar Calendar = Calendar(Monday, Monday.AddDays(7));

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    [Test]
    public async Task At_12_20_the_candle_opened_at_12_00_is_live()
    {
        (LiveCandleHub hub, _, _) = Hub(At(Monday, 12, 20, 5), minutes => [.. Enumerable.Range(0, 20).Select(minute => Candle(Msk(Monday, 12, minute), "300"))]);
        using var stop = new CancellationTokenSource();
        await using IAsyncEnumerator<LiveCandle> candles = hub.Listen("SBER", Hour, stop.Token).GetAsyncEnumerator(stop.Token);

        Assert.That(await candles.MoveNextAsync(), Is.True);

        Assert.That((candles.Current.OpenTime, candles.Current.Closed, candles.Current.Volume), Is.EqualTo((Msk(Monday, 12), false, 200m)));
        await stop.CancelAsync();
    }

    [Test]
    public async Task At_10_00_20_without_a_minute_yet_the_candle_stands_at_the_last_close_of_the_day_before()
    {
        // Friday's session ends at 18:59; the minute 18:59 had no trades, 18:58 closed at 297.
        DateOnly friday = Monday.AddDays(-3);
        var calendar = new TradingCalendar([Session(friday), Closed(friday.AddDays(1)), Closed(friday.AddDays(2)), Session(Monday)]);
        (LiveCandleHub hub, _, _) = Hub(At(Monday, 10, 0, 20), _ => [Candle(Msk(friday, 18, 57), "298"), Candle(Msk(friday, 18, 58), "297")], calendar);
        using var stop = new CancellationTokenSource();
        await using IAsyncEnumerator<LiveCandle> candles = hub.Listen("SBER", Hour, stop.Token).GetAsyncEnumerator(stop.Token);

        Assert.That(await candles.MoveNextAsync(), Is.True);

        Assert.That((candles.Current.OpenTime, candles.Current.Close, candles.Current.Volume), Is.EqualTo((Msk(Monday, 10), 297m, 0m)));
        await stop.CancelAsync();
    }

    [Test]
    public async Task When_the_clock_passes_19_00_the_candle_of_18_00_closes_and_no_new_one_goes()
    {
        (LiveCandleHub hub, Feed feed, FakeTimeProvider time) = Hub(At(Monday, 18, 59, 30), _ => [.. Enumerable.Range(0, 59).Select(minute => Candle(Msk(Monday, 18, minute), "300"))]);
        using var stop = new CancellationTokenSource();
        await using IAsyncEnumerator<LiveCandle> candles = hub.Listen("SBER", Hour, stop.Token).GetAsyncEnumerator(stop.Token);
        Assert.That(await candles.MoveNextAsync(), Is.True);
        await Until(() => feed.Active == 1);

        Task<bool> next = candles.MoveNextAsync().AsTask();
        for (int step = 0; step < 500 && !next.IsCompleted; step++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(next, Task.Delay(20));
        }

        Assert.That(await next, Is.True);
        Assert.That((candles.Current.OpenTime, candles.Current.Closed), Is.EqualTo((Msk(Monday, 18), true)));
        Task<bool> after = candles.MoveNextAsync().AsTask();
        for (int step = 0; step < 30; step++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(after, Task.Delay(10));
        }

        Assert.That(after.IsCompleted, Is.False, "no live candle after the close of the session");
        await stop.CancelAsync();
        // The move under way ends with the cancellation before the enumerator is disposed: an async iterator may not be
        // disposed while it moves.
        try
        {
            Assert.That(await after, Is.False, "the candles end with the page");
        }
        catch (OperationCanceledException)
        {
            // Or the move ends cancelled.
        }
    }

    // Change add-moex-shares, second round, finding 2, and third round, finding N2: the minute 18:59 of the closing auction
    // comes seconds after the clock closed the window 18:00–19:00. It opens no window again and no closed candle of that one
    // minute ever goes; the closed candle of 18:00 goes again, built from all its minutes with the late one, once for each
    // update of the late minute that changes it.
    [Test]
    public async Task The_minute_18_59_after_19_00_sends_the_candle_of_18_00_again_with_the_auction_price_and_never_a_candle_of_one_minute()
    {
        (LiveCandleHub hub, Feed feed, FakeTimeProvider time) = Hub(At(Monday, 18, 59, 30), _ => [.. Enumerable.Range(0, 59).Select(minute => Candle(Msk(Monday, 18, minute), "300"))]);
        using var stop = new CancellationTokenSource();
        await using IAsyncEnumerator<LiveCandle> candles = hub.Listen("SBER", Hour, stop.Token).GetAsyncEnumerator(stop.Token);
        Assert.That(await candles.MoveNextAsync(), Is.True);
        await Until(() => feed.Active == 1);
        Assert.That(await Next(candles, time), Is.True);
        Assert.That((candles.Current.OpenTime, candles.Current.Closed, candles.Current.Close, candles.Current.Volume), Is.EqualTo((Msk(Monday, 18), true, 300m, 590m)));

        List<LiveCandle> sent = [];
        Task<bool> after = candles.MoveNextAsync().AsTask();
        // Two updates of the late minute, the second one told twice: the same minute again changes nothing.
        foreach (int volume in new[] { 5, 6, 6 })
        {
            feed.Push(new LiveMinute("SBER", Msk(Monday, 18, 59), 301, 302, 301, 301, volume, 301 * volume, Closed: true, null));
            for (int step = 0; step < 10; step++)
            {
                time.Advance(TimeSpan.FromSeconds(1));
                await Task.WhenAny(after, Task.Delay(10));
                if (after.IsCompleted)
                {
                    Assert.That(await after, Is.True);
                    sent.Add(candles.Current);
                    after = candles.MoveNextAsync().AsTask();
                }
            }
        }

        Assert.That(
            sent.Select(candle => (candle.OpenTime, candle.Closed, candle.Open, candle.High, candle.Close, candle.Volume)),
            Is.EqualTo(new[] { (Msk(Monday, 18), true, 300m, 302m, 301m, 595m), (Msk(Monday, 18), true, 300m, 302m, 301m, 596m) }),
            "the same window from all its minutes, one correction for each update that changes the minute");
        await End(stop, after);
    }

    // Third round, finding N2: a page that began to listen after the close holds no minute of the window 18:00–19:00, and a
    // candle built from the late minute alone would be wrong — none goes.
    [Test]
    public async Task A_page_opened_after_19_00_gets_no_candle_from_the_late_minute_18_59()
    {
        (LiveCandleHub hub, Feed feed, FakeTimeProvider time) = Hub(At(Monday, 19, 0, 5), _ => [.. Enumerable.Range(0, 59).Select(minute => Candle(Msk(Monday, 18, minute), "300"))]);
        using var stop = new CancellationTokenSource();
        await using IAsyncEnumerator<LiveCandle> candles = hub.Listen("SBER", Hour, stop.Token).GetAsyncEnumerator(stop.Token);
        Task<bool> after = candles.MoveNextAsync().AsTask();
        await Until(() => feed.Active == 1);

        feed.Push(new LiveMinute("SBER", Msk(Monday, 18, 59), 301, 301, 301, 301, 5, 1505, Closed: true, null));
        for (int step = 0; step < 10; step++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(after, Task.Delay(10));
        }

        Assert.That(after.IsCompleted, Is.False, after.IsCompletedSuccessfully && after.Result ? $"a candle went: {candles.Current}" : "the candles ended");
        await End(stop, after);
    }

    // Third round, finding N2: a window that closed without a minute held — a quiet hour, or a seed still loading — gets
    // no candle of the late minute alone either.
    [Test]
    public async Task A_window_closed_without_a_minute_gets_no_candle_from_the_late_minute_alone()
    {
        (LiveCandleHub hub, Feed feed, FakeTimeProvider time) = Hub(At(Monday, 18, 59, 30), _ => []);
        using var stop = new CancellationTokenSource();
        await using IAsyncEnumerator<LiveCandle> candles = hub.Listen("SBER", Hour, stop.Token).GetAsyncEnumerator(stop.Token);
        Task<bool> after = candles.MoveNextAsync().AsTask();
        await Until(() => feed.Active == 1);
        for (int step = 0; step < 40; step++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(after, Task.Delay(10));
        }

        feed.Push(new LiveMinute("SBER", Msk(Monday, 18, 59), 301, 301, 301, 301, 5, 1505, Closed: true, null));
        for (int step = 0; step < 10; step++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(after, Task.Delay(10));
        }

        Assert.That(after.IsCompleted, Is.False, after.IsCompletedSuccessfully && after.Result ? $"a candle went: {candles.Current}" : "the candles ended");
        await End(stop, after);
    }

    // Third round, finding N2: in the middle of the session the next window is open already, and a late minute of the
    // window before it is dropped as the late minute of a pair is — the page would take the old candle for the live one.
    [Test]
    public async Task A_late_minute_of_a_window_closed_in_the_middle_of_the_session_is_not_sent_again()
    {
        (LiveCandleHub hub, Feed feed, FakeTimeProvider time) = Hub(At(Monday, 12, 59, 30), _ => [.. Enumerable.Range(0, 59).Select(minute => Candle(Msk(Monday, 12, minute), "300"))]);
        using var stop = new CancellationTokenSource();
        await using IAsyncEnumerator<LiveCandle> candles = hub.Listen("SBER", Hour, stop.Token).GetAsyncEnumerator(stop.Token);
        Assert.That(await candles.MoveNextAsync(), Is.True);
        await Until(() => feed.Active == 1);
        Assert.That(await Next(candles, time), Is.True);
        Assert.That((candles.Current.OpenTime, candles.Current.Closed), Is.EqualTo((Msk(Monday, 12), true)));

        feed.Push(new LiveMinute("SBER", Msk(Monday, 12, 59), 301, 301, 301, 301, 5, 1505, Closed: true, null));
        feed.Push(new LiveMinute("SBER", Msk(Monday, 13, 0), 302, 302, 302, 302, 7, 2114, Closed: false, null));
        Assert.That(await Next(candles, time), Is.True);

        Assert.That((candles.Current.OpenTime, candles.Current.Closed, candles.Current.Volume), Is.EqualTo((Msk(Monday, 13), false, 7m)));
        await stop.CancelAsync();
    }

    // Moves to the next candle while the clock goes a second at a time.
    private static async Task<bool> Next(IAsyncEnumerator<LiveCandle> candles, FakeTimeProvider time)
    {
        Task<bool> next = candles.MoveNextAsync().AsTask();
        for (int step = 0; step < 500 && !next.IsCompleted; step++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(next, Task.Delay(20));
        }

        return await next;
    }

    // The move under way ends with the cancellation before the enumerator is disposed: an async iterator may not be disposed
    // while it moves.
    private static async Task End(CancellationTokenSource stop, Task<bool> move)
    {
        await stop.CancelAsync();
        try
        {
            Assert.That(await move, Is.False, "the candles end with the page");
        }
        catch (OperationCanceledException)
        {
            // Or the move ends cancelled.
        }
    }

    private static (LiveCandleHub Hub, Feed Feed, FakeTimeProvider Time) Hub(DateTimeOffset now, Func<TimeSpan, IReadOnlyList<HistoryCandle>> minutes, TradingCalendar? calendar = null)
    {
        var time = new FakeTimeProvider(now);
        var history = new FakeRecentHistory();
        history.Candles["sber"] = (interval, _) => minutes(interval);
        var feed = new Feed();
        return (new LiveCandleHub(feed, history, new Catalog(), time, new Calendars(calendar ?? Calendar)), feed, time);
    }

    private static DateTimeOffset At(DateOnly day, int hour, int minute, int second)
    {
        return Msk(day, hour, minute).AddSeconds(second);
    }

    private static HistoryCandle Candle(DateTimeOffset open, string close)
    {
        return new HistoryCandle(open, close, close, close, close, "10", null, null);
    }

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            Assert.That(timeout.IsCancellationRequested, Is.False, "not in time");
            await Task.Delay(10, CancellationToken.None);
        }
    }

    private sealed class Catalog : IInstrumentCatalog
    {
        public Task<IReadOnlyList<Instrument>> LinearUsdtPerpetuals(CancellationToken cancellation)
        {
            return Task.FromResult<IReadOnlyList<Instrument>>([new Instrument("btc", "BTCUSDT")]);
        }

        public Task<IReadOnlyList<Instrument>> Shares(IReadOnlyCollection<string> pairs, CancellationToken cancellation)
        {
            return Task.FromResult<IReadOnlyList<Instrument>>([Instrument.ShareOf("sber", "SBER", new ShareTerms("uid-sber", "Сбер Банк", 10, 0.01m, ShortEnabled: true))]);
        }
    }

    private sealed class Calendars(TradingCalendar calendar) : ITradingCalendarProvider
    {
        public ValueTask<TradingCalendar> Get(MarketExchange exchange, CancellationToken cancellation)
        {
            return ValueTask.FromResult(exchange == MarketExchange.TInvest ? calendar : TradingCalendar.Always);
        }
    }

    private sealed class Feed : IMarketFeed
    {
        private readonly Channel<MarketEvent> _channel = Channel.CreateUnbounded<MarketEvent>();
        private int _active;

        public int Active => Volatile.Read(ref _active);

        public void Push(MarketEvent item)
        {
            _channel.Writer.TryWrite(item);
        }

        public async IAsyncEnumerable<MarketEvent> Subscribe(MarketSubscription subscription, [EnumeratorCancellation] CancellationToken cancellation)
        {
            Interlocked.Increment(ref _active);
            try
            {
                Channel<MarketEvent> channel = _channel;
                await foreach (MarketEvent item in channel.Reader.ReadAllAsync(cancellation))
                {
                    yield return item;
                }
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }
    }
}
