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

    // Change add-moex-shares, second round, finding 2: the minute 18:59 of the closing auction comes seconds after the clock
    // closed the window 18:00–19:00; it opens no window again and no second closed candle of one minute goes.
    [Test]
    public async Task The_minute_18_59_after_19_00_sends_no_second_closed_candle()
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
        Assert.That((candles.Current.OpenTime, candles.Current.Closed, candles.Current.Volume), Is.EqualTo((Msk(Monday, 18), true, 590m)));

        Task<bool> after = candles.MoveNextAsync().AsTask();
        for (int update = 0; update < 3; update++)
        {
            feed.Push(new LiveMinute("SBER", Msk(Monday, 18, 59), 301, 301, 301, 301, 5 + update, 1505, Closed: true, null));
            for (int step = 0; step < 10; step++)
            {
                time.Advance(TimeSpan.FromSeconds(1));
                await Task.WhenAny(after, Task.Delay(10));
            }
        }

        Assert.That(after.IsCompleted, Is.False, after.IsCompletedSuccessfully && after.Result ? $"a candle went: {candles.Current}" : "the candles ended");
        await stop.CancelAsync();
        try
        {
            Assert.That(await after, Is.False, "the candles end with the page");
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
