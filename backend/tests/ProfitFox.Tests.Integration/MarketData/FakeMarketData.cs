using Google.Protobuf.WellKnownTypes;

using Grpc.Core;

using ProfitFox.Infrastructure.Clients.MarketData.Protos;

namespace ProfitFox.Tests.Integration.MarketData;

/// <summary>
///     What the fake market-data service answers: a coverage of the whole window from <see cref="CoveredFrom" />, 4h or 1m
///     candles in it, a payment every 8 hours, an error when <see cref="Failure" /> is set, a broken stream while <see cref="Drops" /> lasts, or a hold when <see cref="BeforeCandles" /> or <see cref="BeforeInterest" /> is set. It records the requests.
///     As the real service, it holds past days only and refuses a window that ends after the start of the current UTC day of <see cref="Time" />.
/// </summary>
public sealed class FakeMarketData
{
    public static readonly DateTimeOffset CoveredFrom = new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero);

    public List<CandleHistoryRequest> CandleRequests { get; } = [];

    public List<FundingPaymentHistoryRequest> FundingRequests { get; } = [];

    /// <summary>
    ///     The calls of <c>OpenInterestFeed.History</c> (task 18.2).
    /// </summary>
    public List<OpenInterestHistoryRequest> InterestRequests { get; } = [];

    /// <summary>
    ///     The calls of <c>LongShortRatioFeed.History</c> (change redesign-pair-page, task 6.1).
    /// </summary>
    public List<LongShortRatioHistoryRequest> LongShortRequests { get; } = [];

    /// <summary>
    ///     The instruments the service keeps no long/short ratio of (change redesign-pair-page): a contract on a share.
    /// </summary>
    public HashSet<string> NoLongShort { get; } = [];

    /// <summary>
    ///     Whether the REST of the long/short ratio answers 500 (change redesign-pair-page, task 6.4).
    /// </summary>
    public bool LongShortRestFailure { get; set; }

    /// <summary>
    ///     The stored minutes of liquidations of each instrument (change redesign-pair-page, task 5.2): only minutes with a
    ///     record, as the service keeps them.
    /// </summary>
    public Dictionary<string, List<FakeLiquidation>> Liquidations { get; } = [];

    /// <summary>
    ///     Whether the REST of the liquidations answers 500 (change redesign-pair-page, task 5.2).
    /// </summary>
    public bool LiquidationsFailure { get; set; }

    /// <summary>
    ///     The book now of each instrument as the service writes it, JSON (change add-pair-order-book, task 1.3); an instrument
    ///     without one answers with the book that is not collected.
    /// </summary>
    public Dictionary<string, string> OrderBooks { get; } = [];

    /// <summary>
    ///     The history of walls of each instrument (change add-pair-order-book, task 1.3).
    /// </summary>
    public Dictionary<string, List<FakeWall>> Walls { get; } = [];

    /// <summary>
    ///     The stored minutes of the book of each instrument (change add-pair-order-book, task 5.1).
    /// </summary>
    public Dictionary<string, List<FakeBookMinute>> BookMinutes { get; } = [];

    /// <summary>
    ///     The columns of the map of the book of each instrument (change add-pair-order-book, task 7.1).
    /// </summary>
    public Dictionary<string, List<FakeMapColumn>> MapColumns { get; } = [];

    /// <summary>
    ///     The most columns an answer of the map gives; 200 as the service.
    /// </summary>
    public int MapPerPage { get; set; } = 200;

    /// <summary>
    ///     The most walls an answer of the history gives; 1000 as the service.
    /// </summary>
    public int WallsPerPage { get; set; } = 1000;

    /// <summary>
    ///     The status the reads of the order book answer with instead of the book, null to answer (change add-pair-order-book,
    ///     task 1.3): 500 as a failure of the service, 502 as Bybit not giving the book of a spot pair.
    /// </summary>
    public int? OrderBookFailure { get; set; }

    /// <summary>
    ///     Whether the reads of the book now hang until the request is given up (change add-pair-order-book, task 4.3).
    /// </summary>
    public bool OrderBookHang { get; set; }

    /// <summary>
    ///     Whether the REST of the funding rate answers 500 (change redesign-pair-page, task 7.2).
    /// </summary>
    public bool FundingRateFailure { get; set; }

    /// <summary>
    ///     Whether the REST of the funding payments answers 500 (change redesign-pair-page, review of group 7).
    /// </summary>
    public bool FundingFailure { get; set; }

    public StatusCode? Failure { get; set; }

    /// <summary>
    ///     The live feeds (change add-ideas-and-market, task 5.2): minute candles, funding payments, funding rates and open
    ///     interest, each with its stored items and its subscribers.
    /// </summary>
    public FakeLiveFeed<CandleUpdate> Minutes { get; } = new FakeLiveFeed<CandleUpdate>(candle => candle.OpenTime.ToDateTimeOffset());

    /// <summary>
    ///     The live minutes of the shares of T-Invest (change add-moex-shares): the subscription of <c>EXCHANGE_TINVEST</c>.
    /// </summary>
    public FakeLiveFeed<CandleUpdate> ShareMinutes { get; } = new FakeLiveFeed<CandleUpdate>(candle => candle.OpenTime.ToDateTimeOffset());

    public FakeLiveFeed<FundingPaymentUpdate> Payments { get; } = new FakeLiveFeed<FundingPaymentUpdate>(payment => payment.Time.ToDateTimeOffset());

    public FakeLiveFeed<FundingRateUpdate> Rates { get; } = new FakeLiveFeed<FundingRateUpdate>(rate => rate.Time.ToDateTimeOffset());

    public FakeLiveFeed<OpenInterestUpdate> OpenInterest { get; } = new FakeLiveFeed<OpenInterestUpdate>(point => point.Time.ToDateTimeOffset());

    /// <summary>
    ///     The catalog the service lists now: <see cref="MarketDataServer.Catalog" /> unless a test changes it.
    /// </summary>
    public string Catalog { get; set; } = MarketDataServer.Catalog;

    /// <summary>
    ///     Where the REST of recent history of an instrument starts, by its id, when not at <see cref="CoveredFrom" /> (change
    ///     add-moex-shares): a share with two years of history.
    /// </summary>
    public Dictionary<string, DateTimeOffset> CoveredFroms { get; } = [];

    /// <summary>
    ///     The catalog of shares of T-Invest the service lists now (change add-moex-shares): <see cref="MarketDataServer.SharesCatalog" />
    ///     unless a test changes it.
    /// </summary>
    public string SharesCatalog { get; set; } = MarketDataServer.SharesCatalog;

    /// <summary>
    ///     How many times the catalog of shares was read.
    /// </summary>
    public int SharesCatalogReads { get; set; }

    /// <summary>
    ///     The status the catalog of shares answers with instead of the catalog, when set (second round, finding 3).
    /// </summary>
    public int? SharesCatalogFailure { get; set; }

    /// <summary>
    ///     While set, the catalog of shares answers only once it completes (second round, finding 4).
    /// </summary>
    public TaskCompletionSource? SharesCatalogGate { get; set; }

    /// <summary>
    ///     While set, the trading schedule answers only once it completes (second round, finding 4).
    /// </summary>
    public TaskCompletionSource? ScheduleGate { get; set; }

    /// <summary>
    ///     How many times the catalog of Bybit was read.
    /// </summary>
    public int CatalogReads { get; set; }

    /// <summary>
    ///     How the service fails every request, REST and gRPC alike (review of group 11): it holds the request without an
    ///     answer, breaks the connection, or answers after <see cref="SlowAnswer" />. None by default.
    /// </summary>
    public FakeOutage Outage { get; set; }

    /// <summary>
    ///     Whether <see cref="Outage" /> starts only once the catalog of Bybit was answered: the service fails while the page
    ///     is open, not from the start.
    /// </summary>
    public bool OutageAfterCatalog { get; set; }

    /// <summary>
    ///     How long a slow service takes to answer.
    /// </summary>
    public TimeSpan SlowAnswer { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    ///     Whether a request of this path fails with 500 once its outage passed: a read that fails late (closing review of group
    ///     11).
    /// </summary>
    public Func<string, bool>? FailWhen { get; set; }

    /// <summary>
    ///     The share of the volume of a candle bigger than a minute whose buys are known (market-data v24, change
    ///     redesign-pair-page, group 12): under 1 the candle has no <c>buyVolume</c> and tells that share in
    ///     <c>sidedVolume</c> and its buys in <c>sidedBuyVolume</c>.
    /// </summary>
    public decimal SidedShare { get; set; } = 1;

    /// <summary>
    ///     Whether the candles come without <c>sidedVolume</c> and <c>sidedBuyVolume</c>, as from a service older than v24.
    /// </summary>
    public bool WithoutSidedVolumes { get; set; }

    /// <summary>
    ///     Whether the catalog of Bybit was answered once.
    /// </summary>
    public bool CatalogAnswered { get; set; }

    /// <summary>
    ///     The outage a request meets now: none before the catalog was answered when it starts after it.
    /// </summary>
    public FakeOutage OutageNow()
    {
        lock (this)
        {
            return OutageAfterCatalog && !CatalogAnswered ? FakeOutage.None : Outage;
        }
    }

    /// <summary>
    ///     The days of the trading schedule of T-Invest the service knows (change add-moex-shares): a day not here is not in
    ///     the answer. Empty unless a test fills it.
    /// </summary>
    public List<FakeScheduleDay> Schedule { get; } = [];

    /// <summary>
    ///     The answer of the schedule instead of the days, when set: a failure of the service.
    /// </summary>
    public int? ScheduleFailure { get; set; }

    /// <summary>
    ///     The path and query of every request of the trading schedule.
    /// </summary>
    public List<string> ScheduleQueries { get; } = [];

    /// <summary>
    ///     The requests to the REST of recent history, as «candles btc 1h», «funding btc», «open-interest btc 1h».
    /// </summary>
    public List<string> RestRequests { get; } = [];

    /// <summary>
    ///     The path and query of every request to the REST of recent history, as sent (task 18.1).
    /// </summary>
    public List<string> RestQueries { get; } = [];

    /// <summary>
    ///     The ids of the instruments whose history the service is still loading: its REST answers <c>202</c> with
    ///     <c>"loading": true</c> and an empty list for them.
    /// </summary>
    public HashSet<string> Loading { get; } = [];

    /// <summary>
    ///     The clock of the live feeds, set on all four at once.
    /// </summary>
    public TimeProvider FeedTime
    {
        set
        {
            Minutes.Time = value;
            ShareMinutes.Time = value;
            Payments.Time = value;
            Rates.Time = value;
            OpenInterest.Time = value;
        }
    }

    /// <summary>
    ///     The close of every candle of an instrument by its id, when it is not the usual one (change add-ideas-and-market):
    ///     a test changes the history of a pair with it.
    /// </summary>
    public Dictionary<string, string> Closes { get; } = [];

    /// <summary>
    ///     The close of a candle of the history of an instrument by its id and open time, when it gives one (change
    ///     add-moex-shares): a test makes the prices of a share move with it.
    /// </summary>
    public Func<string, DateTimeOffset, string?>? CloseAt { get; set; }

    /// <summary>
    ///     The high, the low and the close of a candle of an instrument by its id, open time and interval, when it gives them
    ///     (change redesign-pair-page, task 8.3): a test makes the levels and the indicators of a pair with it, in the history
    ///     and in the REST alike.
    /// </summary>
    public Func<string, DateTimeOffset, TimeSpan, (decimal High, decimal Low, decimal Close)?>? PricesAt { get; set; }

    /// <summary>
    ///     The candles of the REST of recent history without trades, by instrument and open time (second round, finding 9):
    ///     the service covers them and gives no candle, as T-Invest gives none for a quiet window of a share.
    /// </summary>
    public Func<string, DateTimeOffset, bool>? QuietAt { get; set; }

    /// <summary>
    ///     How far the REST candles of an instrument, by its id, lag behind the clock (third round of add-moex-shares, finding
    ///     N1): the service covers and gives its candles only up to the boundary of the interval not later than the clock less
    ///     the lag, as the real service does while the freshest minutes of a share are not synced yet.
    /// </summary>
    public Dictionary<string, TimeSpan> CoveredLags { get; } = [];

    /// <summary>
    ///     The holes in the REST candles of an instrument, by its id (third round, finding N1): the service neither covers a
    ///     candle that touches a hole nor gives it.
    /// </summary>
    public Dictionary<string, List<(DateTimeOffset From, DateTimeOffset Until)>> Holes { get; } = [];

    private int _drops;

    /// <summary>
    ///     How many of the next reads, candles or funding, the service breaks off after the coverage and the first item, as a
    ///     dropped connection does (task 12.12): the client is left with a broken stream and part of the history.
    /// </summary>
    public int Drops
    {
        get => Volatile.Read(ref _drops);
        set => Volatile.Write(ref _drops, value);
    }

    /// <summary>
    ///     The clock of the test: the current UTC day by it is not held yet. The API of a test sets it to its own clock.
    /// </summary>
    public TimeProvider Time { get; set; } = TimeProvider.System;

    /// <summary>
    ///     Awaited by every candle request after it is recorded and before it is answered, with the token of the call: a test
    ///     holds a run on a pair with it, and the hold ends when the run drops the call.
    /// </summary>
    public Func<CandleHistoryRequest, CancellationToken, Task>? BeforeCandles { get; set; }

    /// <summary>
    ///     Awaited by every call of <c>OpenInterestFeed.History</c> after it is recorded and before it is answered, with the
    ///     token of the call: a test holds the history of open interest with it (task 23.2).
    /// </summary>
    public Func<OpenInterestHistoryRequest, CancellationToken, Task>? BeforeInterest { get; set; }

    /// <summary>
    ///     Where the history ends, if anywhere: a shorter history keeps the tests fast.
    /// </summary>
    public static DateTimeOffset? CoveredUntil { get; set; }

    /// <summary>
    ///     The rate of the payment at <paramref name="time" />: 0.0006 for every third payment, 0.0001 otherwise, so the
    ///     rate crosses 0.05 % once a day.
    /// </summary>
    public static string RateAt(DateTimeOffset time)
    {
        long payment = (long)((time - CoveredFrom).TotalHours / 8);
        return payment % 3 == 1 ? "0.0006" : "0.0001";
    }

    /// <summary>
    ///     Refuses, as the real service does, a window that ends after the start of the current UTC day: that day is not
    ///     held yet.
    /// </summary>
    public void CheckPastDays(Timestamp to)
    {
        DateTimeOffset now = Time.GetUtcNow();
        var today = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, TimeSpan.Zero);
        if (to.ToDateTimeOffset() > today)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, $"the window must end at {today:yyyy-MM-ddTHH:mm} or before"));
        }
    }

    /// <summary>
    ///     Whether this read is to be broken off: one of <see cref="Drops" /> is used up by it.
    /// </summary>
    public bool TakeDrop()
    {
        int drops;
        do
        {
            drops = Volatile.Read(ref _drops);
            if (drops <= 0)
            {
                return false;
            }
        }
        while (Interlocked.CompareExchange(ref _drops, drops - 1, drops) != drops);

        return true;
    }

    /// <summary>
    ///     Breaks off the call as a dropped connection does: the client reads a broken stream.
    /// </summary>
    public static Exception Drop(ServerCallContext context)
    {
        context.GetHttpContext().Abort();
        return new IOException("the fake service dropped the read");
    }

    public static InstrumentCoverage CoverageOf(string instrument, Timestamp from, Timestamp to)
    {
        DateTimeOffset start = from.ToDateTimeOffset() > CoveredFrom ? from.ToDateTimeOffset() : CoveredFrom;
        DateTimeOffset end = CoveredUntil is { } until && until < to.ToDateTimeOffset() ? until : to.ToDateTimeOffset();
        var coverage = new InstrumentCoverage { InstrumentId = instrument };
        if (start < end)
        {
            coverage.Ranges.Add(new TimeRange { From = Timestamp.FromDateTimeOffset(start), Until = Timestamp.FromDateTimeOffset(end) });
        }

        return coverage;
    }
}

/// <summary>
///     How the fake service fails (review of group 11): it accepts a request and never answers, breaks the connection, or
///     answers late.
/// </summary>
public enum FakeOutage
{
    None,
    Hang,
    Reset,
    Slow
}
