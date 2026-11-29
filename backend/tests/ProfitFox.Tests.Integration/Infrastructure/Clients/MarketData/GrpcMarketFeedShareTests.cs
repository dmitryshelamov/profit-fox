using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Ports.MarketData.Feed;
using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Infrastructure.Clients.MarketData;
using ProfitFox.Infrastructure.Clients.MarketData.Protos;
using ProfitFox.Tests.Integration.MarketData;
using ProfitFox.Tests.Integration.Worker;
using ProfitFox.Tests.Shared.Logging;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.MarketData;

/// <summary>
///     Change add-moex-shares, task 7.1: spec market-live-feed «Живая лента акций» and «Молчание ленты акций» over the
///     <c>Subscribe</c> of the fake market-data service — the minutes of the shares by a subscription of their own, only those
///     of the main session, watched only in the session.
/// </summary>
public sealed class GrpcMarketFeedShareTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);

    private static readonly TInvestSettings Shares = new TInvestSettings(Enabled: true, HistoryStart: new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero));

    [Test]
    public async Task A_minute_of_SBER_at_12_00_comes_and_one_at_20_30_does_not()
    {
        await using MarketDataServer server = await Server();
        await using ShareReader reader = await ShareReader.Start(server, new FakeTimeProvider(Msk(Monday, 12, 5)));

        server.Data.ShareMinutes.Push(Minute("sber", Msk(Monday, 8, 15)));
        server.Data.ShareMinutes.Push(Minute("sber", Msk(Monday, 20, 30)));
        server.Data.ShareMinutes.Push(Minute("sber", Msk(Monday, 12)));
        server.Data.ShareMinutes.Push(Minute("sber", Msk(Monday, 18, 59)));

        await reader.Until<LiveMinute>(minute => minute.OpenTime == Msk(Monday, 18, 59));
        Assert.That(reader.Minutes.Select(minute => (minute.Symbol, minute.OpenTime)), Is.EqualTo(new[] { ("SBER", Msk(Monday, 12)), ("SBER", Msk(Monday, 18, 59)) }));
    }

    [Test]
    public async Task The_set_of_shares_comes_with_the_pairs_and_a_share_is_no_pair()
    {
        await using MarketDataServer server = await Server();
        await using ShareReader reader = await ShareReader.Start(server, new FakeTimeProvider(Msk(Monday, 12)));

        MarketPairs listed = await reader.Until<MarketPairs>(pairs => pairs.Shares.Count > 0);

        Assert.That(listed.Shares.Select(share => share.Symbol), Is.EqualTo(new[] { "GAZP", "SBER" }));
        Assert.That(listed.Pairs.Select(pair => pair.Symbol), Has.None.EqualTo("SBER"));
    }

    [Test]
    public async Task The_turnover_of_a_minute_of_a_share_is_the_estimate_of_the_service()
    {
        await using MarketDataServer server = await Server();
        await using ShareReader reader = await ShareReader.Start(server, new FakeTimeProvider(Msk(Monday, 12, 5)));
        CandleUpdate minute = Minute("sber", Msk(Monday, 12));
        (minute.Volume, minute.High, minute.Low, minute.Close) = ("1000", "303", "297", "303");

        server.Data.ShareMinutes.Push(minute);

        LiveMinute told = await reader.Until<LiveMinute>(_ => true);
        Assert.That(told.Turnover, Is.EqualTo(301_000m), "not 303 000");
    }

    [Test]
    public async Task A_break_of_the_feed_of_shares_is_caught_up_and_the_feed_of_pairs_goes_on()
    {
        await using MarketDataServer server = await Server();
        var time = new FakeTimeProvider(Msk(Monday, 12, 30));
        await using ShareReader reader = await ShareReader.Start(server, time);
        server.Data.ShareMinutes.Push(Minute("sber", Msk(Monday, 12, 20)));
        await reader.Until<LiveMinute>(minute => minute.OpenTime == Msk(Monday, 12, 20));

        server.Data.ShareMinutes.Drop();
        // Ten minutes the subscription did not hear: the service keeps them, and the new subscription replays them.
        for (int minute = 21; minute <= 30; minute++)
        {
            server.Data.ShareMinutes.Store(Minute("sber", Msk(Monday, 12, minute)));
        }

        await Poll.Until("the second subscription of shares", () => Task.FromResult(server.Data.ShareMinutes.Subscriptions.Count >= 2 && server.Data.ShareMinutes.Readers == 1));
        await reader.Until<LiveMinute>(minute => minute.OpenTime == Msk(Monday, 12, 30));

        Assert.That(reader.Minutes.Select(minute => minute.OpenTime).Distinct().Count(), Is.EqualTo(11));
        Assert.That(server.Data.Minutes.Subscriptions, Has.Count.EqualTo(1), "the feed of pairs was never broken");
        Assert.That(reader.Events.OfType<FeedResubscribed>().Select(told => told.Feed), Is.EqualTo(new[] { FeedNames.ShareMinutes }));
    }

    [Test]
    public async Task A_new_share_of_the_catalog_is_told_within_an_hour()
    {
        await using MarketDataServer server = await Server();
        var time = new FakeTimeProvider(Msk(Monday, 12));
        await using ShareReader reader = await ShareReader.Start(server, time, silence: TimeSpan.Zero);
        await reader.Until<MarketPairs>(_ => true);

        server.Data.SharesCatalog = server.Data.SharesCatalog.Replace("\"ticker\": \"GAZP\"", "\"ticker\": \"LKOH\"", StringComparison.Ordinal);
        await Step(time, TimeSpan.FromMinutes(5), () => reader.Events.OfType<MarketPairs>().Any(pairs => pairs.Shares.Any(share => share.Symbol == "LKOH")), most: 12);

        MarketPairs listed = await reader.Until<MarketPairs>(pairs => pairs.Shares.Any(share => share.Symbol == "LKOH"));
        Assert.That(listed.Shares.Select(share => share.Symbol), Does.Contain("LKOH"));
    }

    [Test]
    public async Task Three_minutes_of_silence_at_12_30_break_the_feed_of_shares_with_a_warning()
    {
        await using MarketDataServer server = await Server();
        var time = new FakeTimeProvider(Msk(Monday, 12, 30));
        var log = new ListLogger();
        await using ShareReader reader = await ShareReader.Start(server, time, logger: log);
        server.Data.ShareMinutes.Push(Minute("sber", Msk(Monday, 12, 29)));
        await reader.Until<LiveMinute>(_ => true);

        // The pairs tell a minute every minute; the shares tell nothing.
        for (int minute = 0; minute < 3; minute++)
        {
            server.Data.Minutes.Push(FakeLiveFeedTests.Minute("btc", Msk(Monday, 12, 30 + minute)));
            await Poll.Until("the minute of the pair", () => Task.FromResult(reader.Events.OfType<LiveMinute>().Any(told => told.Symbol == "BTCUSDT" && told.OpenTime == Msk(Monday, 12, 30 + minute))));
            time.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));
        }

        await Poll.Until("the feed of shares subscribed again", () => Task.FromResult(server.Data.ShareMinutes.Subscriptions.Count >= 2));
        Assert.That(server.Data.ShareMinutes.Subscriptions[^1], Is.EqualTo(Msk(Monday, 12, 24)), "from a little before the last minute");
        Assert.That(log.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message), Has.Some.Contains(FeedNames.ShareMinutes));
        Assert.That(server.Data.Minutes.Subscriptions, Has.Count.EqualTo(1), "the silence of the shares does not break the pairs");
    }

    [Test]
    public async Task Four_hours_of_silence_at_night_do_not_break_the_feed_of_shares()
    {
        await using MarketDataServer server = await Server();
        var time = new FakeTimeProvider(Msk(Monday.AddDays(1), 3));
        await using ShareReader reader = await ShareReader.Start(server, time);
        await Poll.Until("the subscription of shares", () => Task.FromResult(server.Data.ShareMinutes.Readers == 1));

        for (int step = 0; step < 16; step++)
        {
            time.Advance(TimeSpan.FromMinutes(15));
            await Task.Delay(20);
        }

        Assert.That(server.Data.ShareMinutes.Subscriptions, Has.Count.EqualTo(1));
    }

    // Second round, finding 4: the pairs start without waiting for the schedule or the catalog of shares.
    [Test]
    public async Task The_pairs_subscribe_and_tell_while_the_schedule_does_not_answer()
    {
        await using MarketDataServer server = await Server();
        server.Data.ScheduleGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using ShareReader reader = await ShareReader.Start(server, new FakeTimeProvider(Msk(Monday, 12, 5)), both: false);

        MarketPairs pairs = await reader.Until<MarketPairs>(listed => listed.Pairs.Count > 0);
        await Poll.Until("the subscription of pairs", () => Task.FromResult(server.Data.Minutes.Readers == 1));
        server.Data.Minutes.Push(FakeLiveFeedTests.Minute("btc", Msk(Monday, 12, 4)));
        await reader.Until<LiveMinute>(minute => minute.Symbol == "BTCUSDT");
        int sharesBefore = server.Data.ShareMinutes.Readers;
        server.Data.ScheduleGate.SetResult();

        MarketPairs withShares = await reader.Until<MarketPairs>(listed => listed.Shares.Count > 0);
        await Poll.Until("the subscription of shares", () => Task.FromResult(server.Data.ShareMinutes.Readers == 1));
        Assert.That(pairs.Shares, Is.Empty, "the pairs did not wait for the shares");
        Assert.That(sharesBefore, Is.Zero, "no subscription of shares before their calendar");
        Assert.That(withShares.Pairs.Select(pair => pair.Symbol), Is.EqualTo(pairs.Pairs.Select(pair => pair.Symbol)));
        Assert.That(server.Data.Minutes.Subscriptions, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task A_catalog_of_shares_that_hangs_does_not_delay_the_pairs()
    {
        await using MarketDataServer server = await Server();
        server.Data.SharesCatalogGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using ShareReader reader = await ShareReader.Start(server, new FakeTimeProvider(Msk(Monday, 12, 5)), both: false);

        await reader.Until<MarketPairs>(listed => listed.Pairs.Count > 0);
        await Poll.Until("the subscription of pairs", () => Task.FromResult(server.Data.Minutes.Readers == 1));
        server.Data.Minutes.Push(FakeLiveFeedTests.Minute("btc", Msk(Monday, 12, 4)));
        await reader.Until<LiveMinute>(minute => minute.Symbol == "BTCUSDT");

        server.Data.SharesCatalogGate.SetResult();
        await reader.Until<MarketPairs>(listed => listed.Shares.Count > 0);
    }

    // Second round, finding 6: a calendar not read at the start is read again a minute later, and nothing is lost.
    [Test]
    public async Task A_schedule_that_fails_at_the_start_is_read_again_a_minute_later_and_its_minutes_come()
    {
        await using MarketDataServer server = await Server();
        server.Data.ScheduleFailure = 503;
        var time = new FakeTimeProvider(Msk(Monday, 12, 5));
        await using ShareReader reader = await ShareReader.Start(server, time, both: false);
        await reader.Until<MarketPairs>(listed => listed.Pairs.Count > 0);
        await Poll.Until("a read of the schedule", () => Task.FromResult(server.Data.ScheduleQueries.Count > 0));
        server.Data.ShareMinutes.Store(Minute("sber", Msk(Monday, 12, 5)));

        int sharesBefore = server.Data.ShareMinutes.Readers;
        server.Data.ScheduleFailure = null;
        await Step(time, TimeSpan.FromSeconds(20), () => server.Data.ShareMinutes.Readers == 1, most: 9);

        Assert.That(sharesBefore, Is.Zero, "no subscription of shares without their calendar");
        await reader.Until<MarketPairs>(listed => listed.Shares.Count > 0);
        LiveMinute minute = await reader.Until<LiveMinute>(told => told.Symbol == "SBER");
        Assert.That(minute.OpenTime, Is.EqualTo(Msk(Monday, 12, 5)), "the minute told while the calendar was not known");
        Assert.That(server.Data.ShareMinutes.Subscriptions[0], Is.EqualTo(Msk(Monday, 12, 5)), "from the start of the subscription, not from now");
    }

    [Test]
    public async Task A_minute_of_a_day_the_schedule_did_not_know_is_told_once_the_schedule_knows_it()
    {
        await using MarketDataServer server = await Server();
        server.Data.Schedule.RemoveAll(day => day.Day.Date == Monday);
        var time = new FakeTimeProvider(Msk(Monday, 12, 5));
        await using ShareReader reader = await ShareReader.Start(server, time);
        server.Data.ShareMinutes.Push(Minute("sber", Msk(Monday, 12)));
        server.Data.Minutes.Push(FakeLiveFeedTests.Minute("btc", Msk(Monday, 12, 1)));
        await reader.Until<LiveMinute>(minute => minute.Symbol == "BTCUSDT");
        bool toldUnknown = reader.Minutes.Any(minute => minute.Symbol == "SBER");

        server.Data.Schedule.Add(new FakeScheduleDay(Session(Monday)));
        await Step(time, TimeSpan.FromSeconds(20), () => reader.Minutes.Any(minute => minute.Symbol == "SBER"), most: 9);

        LiveMinute told = await reader.Until<LiveMinute>(minute => minute.Symbol == "SBER");
        Assert.That(toldUnknown, Is.False, "a minute of a day the calendar does not know is not told");
        Assert.That(told.OpenTime, Is.EqualTo(Msk(Monday, 12)));
        Assert.That(server.Data.ShareMinutes.Subscriptions[^1], Is.LessThanOrEqualTo(Msk(Monday, 12)), "subscribed again from the minute it could not tell");
        Assert.That(server.Data.Minutes.Subscriptions, Has.Count.EqualTo(1));
    }

    // Third round, finding N3: a remembered minute of a day the schedule never learns does not keep the minutes of the next
    // unknown day from being caught up.
    [Test]
    public async Task A_day_the_schedule_never_learns_does_not_block_the_catch_up_of_the_next_unknown_day()
    {
        await using MarketDataServer server = await Server();
        DateOnly sunday = Monday.AddDays(-1);
        server.Data.Schedule.RemoveAll(day => day.Day.Date == sunday || day.Day.Date == Monday);
        var time = new FakeTimeProvider(Msk(Monday, 12, 5));
        await using ShareReader reader = await ShareReader.Start(server, time);
        server.Data.ShareMinutes.Push(Minute("sber", Msk(sunday, 13)));
        server.Data.ShareMinutes.Push(Minute("sber", Msk(Monday, 12)));
        server.Data.Minutes.Push(FakeLiveFeedTests.Minute("btc", Msk(Monday, 12, 1)));
        await reader.Until<LiveMinute>(minute => minute.Symbol == "BTCUSDT");

        // Monday becomes known; Sunday never does.
        server.Data.Schedule.Add(new FakeScheduleDay(Session(Monday)));
        await Step(time, TimeSpan.FromSeconds(20), () => reader.Minutes.Any(minute => minute.Symbol == "SBER"), most: 9);

        LiveMinute told = await reader.Until<LiveMinute>(minute => minute.Symbol == "SBER");
        Assert.That(told.OpenTime, Is.EqualTo(Msk(Monday, 12)), "the minute of the day that became known");
        Assert.That(reader.Minutes.Where(minute => minute.Symbol == "SBER").Select(minute => minute.OpenTime), Has.None.EqualTo(Msk(sunday, 13)));
        Assert.That(server.Data.ShareMinutes.Subscriptions[^1], Is.EqualTo(Msk(Monday, 12)), "subscribed again from the first minute of the day now known, not from Sunday");
    }

    [Test]
    public async Task A_minute_of_a_day_the_schedule_never_learns_is_given_up_with_one_warning_once_the_service_no_longer_holds_it()
    {
        await using MarketDataServer server = await Server();
        DateOnly sunday = Monday.AddDays(-1);
        server.Data.Schedule.RemoveAll(day => day.Day.Date == sunday);
        var time = new FakeTimeProvider(Msk(Monday, 12, 5));
        var log = new ListLogger();
        await using ShareReader reader = await ShareReader.Start(server, time, silence: TimeSpan.Zero, logger: log);
        server.Data.ShareMinutes.Push(Minute("sber", Msk(sunday, 13)));
        server.Data.ShareMinutes.Push(Minute("sber", Msk(sunday, 13, 30)));
        server.Data.Minutes.Push(FakeLiveFeedTests.Minute("btc", Msk(Monday, 12, 4)));
        await reader.Until<LiveMinute>(minute => minute.Symbol == "BTCUSDT");
        string[] GivenUp()
        {
            lock (log.Entries)
            {
                return [.. log.Entries.Where(entry => entry.Level == LogLevel.Warning && entry.Message.Contains("given up", StringComparison.Ordinal)).Select(entry => entry.Message)];
            }
        }

        // Not while the service still holds the minute: it is 23 hours old.
        await Step(time, TimeSpan.FromMinutes(1), () => false, most: 5);
        string[] early = GivenUp();
        // Sunday 13:00 is older than the 24 hours the service catches up from Monday 13:00 on.
        await Step(time, TimeSpan.FromMinutes(5), () => GivenUp().Length > 0, most: 14);
        // The minute of the same day told again is not remembered again.
        server.Data.ShareMinutes.Push(Minute("sber", Msk(sunday, 13, 45)));
        await Step(time, TimeSpan.FromMinutes(5), () => false, most: 12);

        Assert.That(early, Is.Empty);
        Assert.That(GivenUp(), Has.Length.EqualTo(1), "one warning for the day");
        Assert.That(GivenUp()[0], Does.Contain("2026-11-29"));
        Assert.That(server.Data.ShareMinutes.Subscriptions, Has.Count.EqualTo(1), "nothing to subscribe again for");
    }

    // Second round, finding 7: a change of the terms of a share is a change of the set.
    [Test]
    public async Task A_new_lot_of_a_share_is_told_with_the_set()
    {
        await using MarketDataServer server = await Server();
        var time = new FakeTimeProvider(Msk(Monday, 12));
        await using ShareReader reader = await ShareReader.Start(server, time, silence: TimeSpan.Zero);
        await reader.Until<MarketPairs>(listed => listed.Shares.Count > 0);

        server.Data.SharesCatalog = server.Data.SharesCatalog
            .Replace("\"ticker\": \"SBER\", \"rules\": { \"tickSize\": 0.01, \"quantityStep\": 10", "\"ticker\": \"SBER\", \"rules\": { \"tickSize\": 0.01, \"quantityStep\": 100", StringComparison.Ordinal)
            .Replace("\"name\": \"Сбер Банк\", \"shortEnabled\": true", "\"name\": \"Сбербанк\", \"shortEnabled\": false", StringComparison.Ordinal);
        await Step(time, TimeSpan.FromMinutes(5), () => reader.Events.OfType<MarketPairs>().Any(pairs => pairs.Shares.Any(share => share.Share!.Lot == 100)), most: 14);

        MarketPairs listed = await reader.Until<MarketPairs>(pairs => pairs.Shares.Any(share => share.Share!.Lot == 100));
        Assert.That(listed.Shares.Single(share => share.Symbol == "SBER").Share, Is.EqualTo(new ShareTerms("uid-sber", "Сбербанк", 100, 0.01m, ShortEnabled: false)));
    }

    // The clock moved by steps until the feed did what is awaited: a timer of the feed set after a single move would wait for
    // the next one.
    private static async Task Step(FakeTimeProvider time, TimeSpan step, Func<bool> done, int most)
    {
        for (int moved = 0; moved < most && !done(); moved++)
        {
            time.Advance(step);
            await Task.Delay(50);
        }
    }

    private static CandleUpdate Minute(string instrument, DateTimeOffset open)
    {
        return FakeLiveFeedTests.Minute(instrument, open, exchange: ProfitFox.Infrastructure.Clients.MarketData.Protos.Exchange.Tinvest);
    }

    private static async Task<MarketDataServer> Server()
    {
        MarketDataServer server = await MarketDataServer.Start();
        server.Data.Schedule.AddRange(Weekdays(new DateOnly(2026, 11, 1), Monday.AddDays(7)).Select(day => new FakeScheduleDay(day)));
        return server;
    }

    // The events of a feed with the shares on, read in the background.
    private sealed class ShareReader : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly List<MarketEvent> _events = [];
        private Task _reading = Task.CompletedTask;

        public IReadOnlyList<MarketEvent> Events
        {
            get
            {
                lock (_events)
                {
                    return [.. _events];
                }
            }
        }

        public IReadOnlyList<LiveMinute> Minutes => [.. Events.OfType<LiveMinute>()];

        public static async Task<ShareReader> Start(MarketDataServer server, FakeTimeProvider time, TimeSpan? silence = null, ILogger? logger = null, bool both = true)
        {
            server.Data.FeedTime = time;
            var settings = new MarketFeedSettings { RetryDelay = TimeSpan.Zero, FeedSilence = silence ?? TimeSpan.FromMinutes(3) };
            var calendars = new TradingScheduleClient(server.Http, Shares, time);
            var feed = new GrpcMarketFeed(server.Channel, new InstrumentCatalog(server.Http, Shares), time, settings, logger, calendars, shares: true);
            var reader = new ShareReader();
            reader._reading = Task.Run(async () =>
            {
                await foreach (MarketEvent item in feed.Subscribe(new MarketSubscription(Since: null, MinutesOnly: true), reader._stop.Token))
                {
                    lock (reader._events)
                    {
                        reader._events.Add(item);
                    }
                }
            });
            if (both)
            {
                await reader.Until<MarketPairs>(pairs => pairs.Shares.Count > 0);
                await Poll.Until("both subscriptions of minutes", () => Task.FromResult(server.Data.Minutes.Readers == 1 && server.Data.ShareMinutes.Readers == 1));
            }

            return reader;
        }

        public async Task<T> Until<T>(Func<T, bool> match)
            where T : MarketEvent
        {
            T? found = null;
            await Poll.Until(typeof(T).Name, () =>
            {
                found = Events.OfType<T>().FirstOrDefault(match);
                return Task.FromResult(found is not null);
            });
            return found!;
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            try
            {
                await _reading;
            }
            catch (OperationCanceledException)
            {
                // The reading ends with the token.
            }

            _stop.Dispose();
        }
    }
}
