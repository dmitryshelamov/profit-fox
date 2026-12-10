using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Tests.Shared.Logging;

namespace ProfitFox.Tests.Unit.Application.Services.Market;

/// <summary>
///     Change add-ideas-and-market, task 21.5: the list of instruments of the requests of the chart of a pair is kept in
///     memory for a minute — one read for all, the requests that come while it is read wait for it — and a pair the list
///     kept does not have reads it again. Task 22.2: the read is one for all who wait, with its own cancellation, and a
///     failure reaches them all at once and is remembered for <see cref="ChartPairs.Remember" />.
/// </summary>
public sealed class ChartPairsTests
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 11, 23, 12, 34, 0, TimeSpan.Zero);

    [Test]
    public async Task Requests_within_a_minute_read_the_list_once()
    {
        var catalog = new CountedCatalog("BTCUSDT", "ETHUSDT");
        var clock = new FakeTimeProvider(Now);
        var pairs = new ChartPairs(catalog, clock);

        Instrument? first = await pairs.Find("BTCUSDT", CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(59));
        Instrument? second = await pairs.Find("ETHUSDT", CancellationToken.None);

        Assert.That((first?.Id, second?.Id), Is.EqualTo(("BTCUSDT-id", "ETHUSDT-id")));
        Assert.That(catalog.Reads, Is.EqualTo(1));
    }

    [Test]
    public async Task The_list_is_read_again_a_minute_later()
    {
        var catalog = new CountedCatalog("BTCUSDT");
        var clock = new FakeTimeProvider(Now);
        var pairs = new ChartPairs(catalog, clock);

        await pairs.Find("BTCUSDT", CancellationToken.None);
        clock.Advance(ChartPairs.Keep);
        await pairs.Find("BTCUSDT", CancellationToken.None);

        Assert.That(catalog.Reads, Is.EqualTo(2));
    }

    [Test]
    public async Task Requests_that_come_while_the_list_is_read_wait_for_that_read()
    {
        var catalog = new CountedCatalog("BTCUSDT", "ETHUSDT") { Gate = new TaskCompletionSource() };
        var pairs = new ChartPairs(catalog, new FakeTimeProvider(Now));

        Task<Instrument?>[] finds = [.. new[] { "BTCUSDT", "ETHUSDT", "BTCUSDT" }.Select(symbol => pairs.Find(symbol, CancellationToken.None))];
        await Task.Delay(50);
        catalog.Gate.SetResult();
        Instrument?[] found = await Task.WhenAll(finds);

        Assert.That(found.Select(pair => pair?.Symbol), Is.EqualTo(new[] { "BTCUSDT", "ETHUSDT", "BTCUSDT" }));
        Assert.That(catalog.Reads, Is.EqualTo(1));
    }

    [Test]
    public async Task A_pair_the_list_kept_does_not_have_reads_it_again()
    {
        var catalog = new CountedCatalog("BTCUSDT");
        var pairs = new ChartPairs(catalog, new FakeTimeProvider(Now));
        await pairs.Find("BTCUSDT", CancellationToken.None);

        Instrument? missing = await pairs.Find("NOSUCHUSDT", CancellationToken.None);
        catalog.Symbols = ["BTCUSDT", "NEWUSDT"];
        Instrument? listed = await pairs.Find("NEWUSDT", CancellationToken.None);

        Assert.That(missing, Is.Null);
        Assert.That(listed?.Id, Is.EqualTo("NEWUSDT-id"), "a pair listed after the list was read");
        Assert.That(catalog.Reads, Is.EqualTo(3));
    }

    [Test]
    public async Task A_failed_read_refuses_all_who_wait_for_it_at_once()
    {
        var catalog = new CountedCatalog("BTCUSDT") { Gate = new TaskCompletionSource() };
        var pairs = new ChartPairs(catalog, new FakeTimeProvider(Now));

        Task<Instrument?>[] finds = [.. Enumerable.Range(0, 5).Select(_ => pairs.Find("BTCUSDT", CancellationToken.None))];
        await Task.Delay(50);
        catalog.Gate.SetException(new HistoryUnavailableException("The instrument catalog did not answer."));
        Exception?[] refusals = await Task.WhenAll(finds.Select(Refusal));

        Assert.That(refusals, Has.All.TypeOf<HistoryUnavailableException>());
        Assert.That(catalog.Reads, Is.EqualTo(1), "one read for the five requests");
    }

    [Test]
    public async Task A_failure_is_remembered_for_five_seconds()
    {
        var catalog = new CountedCatalog("BTCUSDT") { Failure = new HistoryUnavailableException("The instrument catalog did not answer.") };
        var clock = new FakeTimeProvider(Now);
        var pairs = new ChartPairs(catalog, clock);

        Exception? first = await Refusal(pairs.Find("BTCUSDT", CancellationToken.None));
        clock.Advance(ChartPairs.Remember - TimeSpan.FromMilliseconds(1));
        Exception? remembered = await Refusal(pairs.Find("BTCUSDT", CancellationToken.None));
        int readsWithin = catalog.Reads;
        clock.Advance(TimeSpan.FromMilliseconds(1));
        catalog.Failure = null;
        Instrument? after = await pairs.Find("BTCUSDT", CancellationToken.None);

        Assert.That(ChartPairs.Remember, Is.EqualTo(TimeSpan.FromSeconds(5)));
        Assert.That(first, Is.TypeOf<HistoryUnavailableException>());
        Assert.That(remembered, Is.SameAs(first), "the same refusal within five seconds");
        Assert.That(readsWithin, Is.EqualTo(1), "no read within five seconds");
        Assert.That(after?.Id, Is.EqualTo("BTCUSDT-id"));
        Assert.That(catalog.Reads, Is.EqualTo(2), "a new read five seconds later");
    }

    // Change redesign-pair-page, defect 3a of the stand: a catalog that stops answering gives the list read last, however
    // old, with a warning in the journal — the page of a pair keeps its header from the snapshot of the base.
    [Test]
    public async Task A_catalog_that_fails_after_a_read_gives_the_list_read_last_with_a_warning()
    {
        var catalog = new CountedCatalog("BTCUSDT");
        var clock = new FakeTimeProvider(Now);
        var log = new ListLogger();
        var pairs = new ChartPairs(catalog, clock, logger: new ListLogger<ChartPairs>(log));
        Instrument? before = await pairs.Find("BTCUSDT", CancellationToken.None);

        catalog.Failure = new HistoryUnavailableException("The instrument catalog did not answer.");
        clock.Advance(TimeSpan.FromHours(2));
        Instrument? after = await pairs.Find("BTCUSDT", CancellationToken.None);
        Exception? unknown = await Refusal(pairs.Find("NEWUSDT", CancellationToken.None));

        Assert.That(after, Is.EqualTo(before));
        // Review of the stand: a symbol the list read last does not have may be listed since — the service does not answer,
        // the pair is not known to be absent.
        Assert.That(unknown, Is.TypeOf<HistoryUnavailableException>(), "a symbol the list read last does not have is refused");
        Assert.That(catalog.Reads, Is.GreaterThanOrEqualTo(2), "the catalog is asked again");
        Assert.That(log.Entries.Where(entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Warning).Select(entry => entry.Message), Has.Some.Contains("list read"));
    }

    // A process that has never read the catalog has nothing to give: the page is refused (502).
    [Test]
    public void A_catalog_never_read_still_refuses()
    {
        var catalog = new CountedCatalog("BTCUSDT") { Failure = new HistoryUnavailableException("The instrument catalog did not answer.") };
        var pairs = new ChartPairs(catalog, new FakeTimeProvider(Now));

        Assert.That(async () => await pairs.Find("BTCUSDT", CancellationToken.None), Throws.InstanceOf<HistoryUnavailableException>());
    }

    // A read that ends before the one who started it has taken its task    // A read that ends before the one who started it has taken its task — the catalog answered at once — is not left as
    // the read under way: its failure is forgotten after five seconds as any other. Found by the test above failing once
    // in thousands of runs: the failed task stayed the read under way, and every request after it got the same refusal.
    [Test]
    public async Task A_read_that_fails_at_once_is_not_left_as_the_read_under_way()
    {
        var catalog = new CountedCatalog("BTCUSDT") { Failure = new HistoryUnavailableException("The instrument catalog did not answer.") };
        var clock = new FakeTimeProvider(Now);
        var pairs = new ChartPairs(catalog, clock);

        Exception? first = await Refusal(AtOnce(() => pairs.Find("BTCUSDT", CancellationToken.None)));
        clock.Advance(ChartPairs.Remember);
        catalog.Failure = null;
        Instrument? after = await AtOnce(() => pairs.Find("BTCUSDT", CancellationToken.None));

        Assert.That(first, Is.TypeOf<HistoryUnavailableException>());
        Assert.That(after?.Id, Is.EqualTo("BTCUSDT-id"));
        Assert.That(catalog.Reads, Is.EqualTo(2), "a new read five seconds later");
    }

    // The same for a read that succeeds at once: a minute later the list is read again, not taken from the ended read.
    [Test]
    public async Task A_read_that_succeeds_at_once_is_not_left_as_the_read_under_way()
    {
        var catalog = new CountedCatalog("BTCUSDT");
        var clock = new FakeTimeProvider(Now);
        var pairs = new ChartPairs(catalog, clock);

        await AtOnce(() => pairs.Find("BTCUSDT", CancellationToken.None));
        clock.Advance(ChartPairs.Keep);
        catalog.Symbols = ["BTCUSDT", "ETHUSDT"];
        Instrument? listedLater = await AtOnce(() => pairs.Find("ETHUSDT", CancellationToken.None));

        Assert.That(listedLater?.Id, Is.EqualTo("ETHUSDT-id"));
        Assert.That(catalog.Reads, Is.EqualTo(2), "a new read a minute later");
    }

    [Test]
    public async Task Cancelling_one_request_does_not_cancel_the_read()
    {
        var catalog = new CountedCatalog("BTCUSDT") { Gate = new TaskCompletionSource() };
        var pairs = new ChartPairs(catalog, new FakeTimeProvider(Now));
        using var cancelled = new CancellationTokenSource();

        Task<Instrument?> first = pairs.Find("BTCUSDT", cancelled.Token);
        Task<Instrument?>[] others = [.. Enumerable.Range(0, 4).Select(_ => pairs.Find("BTCUSDT", CancellationToken.None))];
        await Task.Delay(50);
        await cancelled.CancelAsync();
        Exception? refusal = await Refusal(first);
        bool othersWait = others.All(find => !find.IsCompleted);
        catalog.Gate.SetResult();
        Instrument?[] found = await Task.WhenAll(others);

        Assert.That(refusal, Is.InstanceOf<OperationCanceledException>());
        Assert.That(othersWait, Is.True, "the others still wait for the read");
        Assert.That(found.Select(pair => pair?.Id), Has.All.EqualTo("BTCUSDT-id"));
        Assert.That(catalog.Reads, Is.EqualTo(1));
    }

    /// <summary>
    ///     Task 23.2: a catalog that does not answer within the limit of the page is a refusal (502), not a request held for
    ///     the minute of the timeout of its client; the refusal reaches all who wait and is remembered as any other.
    /// </summary>
    // Second round, finding 3.
    [Test]
    public async Task A_pair_is_found_without_reading_the_shares()
    {
        var catalog = new CountedCatalog("BTCUSDT") { ShareFailure = new HistoryUnavailableException("down") };
        var pairs = new ChartPairs(catalog, new FakeTimeProvider(Now));

        Instrument? found = await pairs.Find("BTCUSDT", CancellationToken.None);

        Assert.That(found?.Symbol, Is.EqualTo("BTCUSDT"));
        Assert.That(catalog.ShareReads, Is.Zero);
    }

    [Test]
    public async Task A_share_is_read_with_the_symbols_of_the_pairs_and_the_pairs_are_read_once()
    {
        var catalog = new CountedCatalog("BTCUSDT", "ETHUSDT") { ShareSymbols = ["SBER"] };
        var pairs = new ChartPairs(catalog, new FakeTimeProvider(Now));

        Instrument? share = await pairs.Find("SBER", CancellationToken.None);
        Instrument? again = await pairs.Find("SBER", CancellationToken.None);

        Assert.That((share?.Symbol, again?.Symbol), Is.EqualTo(("SBER", "SBER")));
        Assert.That(catalog.PairsGiven, Is.EquivalentTo(new[] { "BTCUSDT", "ETHUSDT" }));
        Assert.That((catalog.Reads, catalog.ShareReads), Is.EqualTo((1, 1)), "the shares kept a minute as the pairs are");
    }

    [Test]
    public async Task A_catalog_of_shares_that_fails_makes_a_symbol_unknown_and_refuses_no_pair()
    {
        var catalog = new CountedCatalog("BTCUSDT") { ShareFailure = new HistoryUnavailableException("down") };
        var pairs = new ChartPairs(catalog, new FakeTimeProvider(Now));

        Instrument? unknown = await pairs.Find("NOSUCH", CancellationToken.None);
        Instrument? pair = await pairs.Find("BTCUSDT", CancellationToken.None);

        Assert.That(unknown, Is.Null);
        Assert.That(pair?.Symbol, Is.EqualTo("BTCUSDT"));
    }

    [Test]
    public async Task A_catalog_of_shares_that_hangs_does_not_hold_a_pair()
    {
        var clock = new FakeTimeProvider(Now);
        var catalog = new CountedCatalog("BTCUSDT") { ShareSymbols = ["SBER"], ShareGate = new TaskCompletionSource() };
        var pairs = new ChartPairs(catalog, clock);

        Task<Instrument?> share = pairs.Find("SBER", CancellationToken.None);
        await WaitFor(() => catalog.ShareReads == 1);
        Instrument? pair = await pairs.Find("BTCUSDT", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        clock.Advance(PageReads.Limit);

        Assert.That(pair?.Symbol, Is.EqualTo("BTCUSDT"));
        Assert.That(await share.WaitAsync(TimeSpan.FromSeconds(5)), Is.Null, "a share out of time is unknown");
    }

    [Test]
    public async Task A_share_read_before_is_found_while_the_catalog_of_shares_fails()
    {
        var clock = new FakeTimeProvider(Now);
        var catalog = new CountedCatalog("BTCUSDT") { ShareSymbols = ["SBER"] };
        var pairs = new ChartPairs(catalog, clock);
        await pairs.Find("SBER", CancellationToken.None);

        catalog.ShareFailure = new HistoryUnavailableException("down");
        clock.Advance(ChartPairs.Keep + TimeSpan.FromSeconds(1));
        Instrument? kept = await pairs.Find("SBER", CancellationToken.None);

        Assert.That(kept?.Symbol, Is.EqualTo("SBER"));
    }

    [Test]
    public async Task A_catalog_that_does_not_answer_within_ten_seconds_is_a_refusal_for_all_who_wait()
    {
        var catalog = new CountedCatalog("BTCUSDT") { Gate = new TaskCompletionSource() };
        var clock = new FakeTimeProvider(Now);
        var pairs = new ChartPairs(catalog, clock);

        Task<Instrument?>[] finds = [.. Enumerable.Range(0, 3).Select(_ => pairs.Find("BTCUSDT", CancellationToken.None))];
        await WaitFor(() => catalog.Reads == 1);
        await Task.Delay(50);
        clock.Advance(PageReads.Limit);
        Exception?[] refusals = await Task.WhenAll(finds.Select(find => Refusal(find.WaitAsync(TimeSpan.FromSeconds(5)))));

        Assert.That(refusals, Has.All.TypeOf<HistoryUnavailableException>());
        Assert.That(refusals[0]!.Message, Does.Contain("10"));
        Assert.That(catalog.Reads, Is.EqualTo(1));
    }

    /// <summary>
    ///     Task 23.2, from the review: the timeout of the client of the catalog comes as a <see cref="TaskCanceledException" />
    ///     while no request was cancelled; it is a refusal (502), not an error of the API (500).
    /// </summary>
    [Test]
    public async Task The_timeout_of_the_client_of_the_catalog_is_a_refusal()
    {
        var catalog = new CountedCatalog("BTCUSDT")
        {
            Failure = new TaskCanceledException(
                "The request was canceled due to the configured HttpClient.Timeout of 60 seconds elapsing.",
                new TimeoutException("The operation was canceled.")),
        };
        var pairs = new ChartPairs(catalog, new FakeTimeProvider(Now));

        Exception? refusal = await Refusal(pairs.Find("BTCUSDT", CancellationToken.None));

        Assert.That(refusal, Is.TypeOf<HistoryUnavailableException>());
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (int attempt = 0; attempt < 500 && !condition(); attempt++)
        {
            await Task.Delay(10);
        }
    }

    // Starts a request so that its read ends before the request gets the task of that read: what the thread pool does
    // now and then when the catalog answers at once. Every continuation posted meanwhile runs in place.
    private static Task<Instrument?> AtOnce(Func<Task<Instrument?>> find)
    {
        SynchronizationContext? before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new InPlace());
        try
        {
            Task<Instrument?> started = find();
            Assert.That(started.IsCompleted, Is.True, "the request ended in place");
            return started;
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }
    }

    private sealed class InPlace : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state)
        {
            callback(state);
        }
    }

    private static async Task<Exception?> Refusal(Task<Instrument?> find)
    {
        try
        {
            await find;
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    /// <summary>
    ///     A catalog of the symbols given that counts its reads; with a gate, a read waits for it.
    /// </summary>
    public sealed class CountedCatalog(params string[] symbols) : IInstrumentCatalog
    {
        private int _reads;

        public int Reads => Volatile.Read(ref _reads);

        public string[] Symbols { get; set; } = symbols;

        public TaskCompletionSource? Gate { get; init; }

        public Exception? Failure { get; set; }

        public async Task<IReadOnlyList<Instrument>> LinearUsdtPerpetuals(CancellationToken cancellation)
        {
            Interlocked.Increment(ref _reads);
            if (Gate is not null)
            {
                await Gate.Task.WaitAsync(cancellation);
            }

            if (Failure is not null)
            {
                throw Failure;
            }

            return [.. Symbols.Select(symbol => new Instrument($"{symbol}-id", symbol))];
        }

        public string[] ShareSymbols { get; set; } = [];

        /// <summary>
        ///     The listed instruments of Bybit the coin of a pair is found by (change redesign-pair-page, task 9.3).
        /// </summary>
        public List<CoinListing> CoinListings { get; set; } = [];

        private int _coinReads;

        public int CoinReads => Volatile.Read(ref _coinReads);

        /// <summary>
        ///     A read of the coins waits for it, cancelled with the token of the read.
        /// </summary>
        public TaskCompletionSource? CoinGate { get; set; }

        public Exception? CoinFailure { get; set; }

        public async Task<CoinIndex> Coins(CancellationToken cancellation)
        {
            Interlocked.Increment(ref _coinReads);
            if (CoinGate is not null)
            {
                await CoinGate.Task.WaitAsync(cancellation);
            }

            if (CoinFailure is not null)
            {
                throw CoinFailure;
            }

            return new CoinIndex([.. CoinListings]);
        }

        public Exception? ShareFailure { get; set; }

        public TaskCompletionSource? ShareGate { get; set; }

        private int _shareReads;

        public int ShareReads => Volatile.Read(ref _shareReads);

        public IReadOnlyCollection<string>? PairsGiven { get; private set; }

        public async Task<IReadOnlyList<Instrument>> Shares(IReadOnlyCollection<string> pairs, CancellationToken cancellation)
        {
            Interlocked.Increment(ref _shareReads);
            PairsGiven = pairs;
            if (ShareGate is not null)
            {
                await ShareGate.Task.WaitAsync(cancellation);
            }

            if (ShareFailure is not null)
            {
                throw ShareFailure;
            }

            return [.. ShareSymbols.Where(symbol => !pairs.Contains(symbol)).Select(symbol => Instrument.ShareOf($"{symbol}-id", symbol, new ShareTerms($"uid-{symbol}", symbol, 1, 0.01m, ShortEnabled: false)))];
        }
    }
}
