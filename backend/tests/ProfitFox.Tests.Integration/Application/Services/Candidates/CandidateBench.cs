using System.Globalization;

using Dapper;

using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Candidates;
using ProfitFox.Domain.Entities.Candidates;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Tests.Integration.Exchange;
using ProfitFox.Tests.Shared.Fakes.Exchange;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Ideas;

namespace ProfitFox.Tests.Integration.Application.Services.Candidates;

/// <summary>
///     The pilot of candidates over the test database with a fake public market (change add-idea-candidate-shadow, task 3.3;
///     change use-live-book-in-candidate-pilot): the live book and trades of a pair the test sets and sends by
///     <see cref="FakeLivePairs" />, the minutes and payments of the market-data service the test tells, the rules of the
///     pairs from <see cref="FakeBybit" />, which also records that no order and no private call was made, and a clock the
///     test moves. A processor is a Worker: two of them are two Workers on one journal.
/// </summary>
internal sealed class CandidateBench
{
    public static readonly DateTimeOffset Noon = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    public static readonly Guid Strategy = Guid.Parse("0b6a3f0e-1d7e-4c5b-9a0e-6c2d8b1f4a11");

    public static readonly Guid Other = Guid.Parse("0b6a3f0e-1d7e-4c5b-9a0e-6c2d8b1f4a22");

    public CandidateBench(Action<CandidateSettings>? change = null)
    {
        Settings = Pilot(change);
        Bybit.Pair("BTCUSDT", 100, step: 0.01m, minQuantity: 0.01m, minNotional: 5m).Pair("ETHUSDT", 100, step: 0.01m, minQuantity: 0.01m, minNotional: 5m);
        Live = new FakeLivePairs(Time);
    }

    public FakeTimeProvider Time { get; } = new FakeTimeProvider(Noon);

    public CandidateSettings Settings { get; }

    public FakeBybit Bybit { get; } = new FakeBybit();

    /// <summary>
    ///     The public socket: the book and the trades of the pairs.
    /// </summary>
    public FakeLivePairs Live { get; }

    public FakeMarket Market { get; } = new FakeMarket();

    public ICandidateRepository Candidates { get; } = BenchServices.Get<ICandidateRepository>();

    public IIdeaRepository Ideas { get; } = BenchServices.Get<IIdeaRepository>();

    public static CandidateSettings Pilot(Action<CandidateSettings>? change = null)
    {
        var settings = new CandidateSettings
        {
            Enabled = true,
            Version = "pilot-1",
            Symbols = ["BTCUSDT", "ETHUSDT"],
            Combos =
            [
                new CandidateComboSettings { StrategyId = Strategy.ToString(), StrategyVersion = "4", Timeframe = "4h", Side = "long" },
                new CandidateComboSettings { StrategyId = Other.ToString(), StrategyVersion = "1", Timeframe = "4h", Side = "long" },
                new CandidateComboSettings { StrategyId = Other.ToString(), StrategyVersion = "1", Timeframe = "4h", Side = "short" }
            ],
            NotionalUsdt = 100,
            TakerFee = 0.0005m,
            ExtraCostBps = 5,
            MaxIdeaAge = TimeSpan.FromMinutes(2),
            MinTimeLeft = TimeSpan.FromMinutes(30),
            EntryDelay = TimeSpan.FromSeconds(2),
            AttemptTimeout = TimeSpan.FromSeconds(30),
            GroupWindow = TimeSpan.FromSeconds(2),
            ExitWindow = TimeSpan.FromMinutes(3),
            FundingWait = TimeSpan.FromMinutes(10),
            MaxAttemptsPerUtcDay = 5,
            RequestTimeout = TimeSpan.FromSeconds(5)
        };
        change?.Invoke(settings);
        return settings;
    }

    /// <summary>
    ///     A Worker with the section <c>Candidates</c> of <paramref name="settings" />, by default that of the bench.
    /// </summary>
    public CandidateProcessor Worker(CandidateSettings? settings = null)
    {
        return new CandidateProcessor(Candidates, Ideas, Live, Bybit, Market, Market, new CandidatePilot(settings ?? Settings), Time);
    }

    /// <summary>
    ///     Keeps the profile of the bench, as the scanner does at its start.
    /// </summary>
    public async Task<CandidatePilot> Register(CandidateSettings? settings = null)
    {
        var pilot = new CandidatePilot(settings ?? Settings);
        await pilot.RegisterAsync(Candidates, null, CancellationToken.None);
        return pilot;
    }

    /// <summary>
    ///     A long idea of <see cref="Strategy" /> at noon with a stop 2 % and a target 3 % off its close of 100, written by the
    ///     scanner at <paramref name="available" /> with its event.
    /// </summary>
    public async Task<Idea> Born(
        DateTimeOffset available,
        string symbol = "BTCUSDT",
        Guid? strategy = null,
        int version = 4,
        EntrySide side = EntrySide.Long,
        double stop = 0.02,
        double target = 0.03,
        TimeSpan? after = null,
        DateTimeOffset? moment = null,
        IReadOnlyList<string>? labels = null)
    {
        Idea idea = IdeaGenerator.Generate(strategy: strategy ?? Strategy, version: version, symbol: symbol, side: side, moment: moment ?? Noon, after: after ?? TimeSpan.FromHours(4), stop: stop, target: target, close: 100m, labels: labels);
        CandidatePilot pilot = await Register();
        Time.SetUtcNow(available);
        Assert.That(await Ideas.AddAsync(idea, CancellationToken.None, pilot.Intake(idea, live: true, available)), Is.True);
        return idea;
    }

    /// <summary>
    ///     A public trade of the pair at <paramref name="price" /> made and sent at <paramref name="at" />.
    /// </summary>
    public void Trade(string symbol, decimal price, DateTimeOffset at)
    {
        Time.SetUtcNow(at);
        Live.Trade(symbol, price, at);
    }

    public async Task At(DateTimeOffset now, params CandidateProcessor[] workers)
    {
        Time.SetUtcNow(now);
        await Task.WhenAll(workers.Select(worker => worker.PassAsync(CancellationToken.None)));
    }

    public async Task<CandidateEvent> Event(Guid ideaId)
    {
        Idea idea = (await Ideas.FindAsync(ideaId, CancellationToken.None))!;
        return (await Candidates.GroupEventsAsync(idea.Symbol, idea.Moment, CancellationToken.None)).Single(item => item.IdeaId == ideaId);
    }

    public async Task<CandidateAttempt> Attempt(Guid ideaId)
    {
        CandidateEvent item = await Event(ideaId);
        return (await Candidates.FindAttemptAsync(item.AttemptId!.Value, CancellationToken.None))!;
    }

    public static async Task<int> Count(string table)
    {
        await using Npgsql.NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<int>($"SELECT count(*) FROM {table}");
    }

    /// <summary>
    ///     Every closed minute of the pair from <paramref name="from" />, <paramref name="count" /> of them, at 100.5 with a
    ///     range of ±0.2, but those <paramref name="change" /> gives.
    /// </summary>
    public void Minutes(string symbol, DateTimeOffset from, int count, Func<DateTimeOffset, (decimal High, decimal Low)?>? change = null, params DateTimeOffset[] missing)
    {
        for (int index = 0; index < count; index++)
        {
            DateTimeOffset open = from.AddMinutes(index);
            if (missing.Contains(open))
            {
                continue;
            }

            (decimal high, decimal low) = change?.Invoke(open) ?? (100.7m, 100.3m);
            Market.Add(symbol, open, high, low);
        }
    }

    /// <summary>
    ///     The market-data service: the catalog of the pairs, the closed minutes and the payments the test told.
    /// </summary>
    internal sealed class FakeMarket : IRecentHistory, IInstrumentCatalog
    {
        private readonly Lock _gate = new Lock();
        private readonly Dictionary<string, SortedDictionary<DateTimeOffset, HistoryCandle>> _minutes = new Dictionary<string, SortedDictionary<DateTimeOffset, HistoryCandle>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<HistoryPayment>> _payments = new Dictionary<string, List<HistoryPayment>>(StringComparer.Ordinal);

        public int Reads { get; private set; }

        public void Add(string symbol, DateTimeOffset open, decimal high, decimal low)
        {
            lock (_gate)
            {
                string id = Id(symbol);
                if (!_minutes.TryGetValue(id, out SortedDictionary<DateTimeOffset, HistoryCandle>? minutes))
                {
                    minutes = [];
                    _minutes[id] = minutes;
                }

                minutes[open] = new HistoryCandle(open, Text(100.5m), Text(high), Text(low), Text(100.5m), "10", null, null);
            }
        }

        public void Pay(string symbol, DateTimeOffset time, decimal rate)
        {
            lock (_gate)
            {
                string id = Id(symbol);
                if (!_payments.TryGetValue(id, out List<HistoryPayment>? payments))
                {
                    payments = [];
                    _payments[id] = payments;
                }

                payments.Add(new HistoryPayment(time, Text(rate)));
            }
        }

        public Task<RecentRead<HistoryCandle>> Candles(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation)
        {
            lock (_gate)
            {
                Reads++;
                HistoryCandle[] items = _minutes.TryGetValue(instrumentId, out SortedDictionary<DateTimeOffset, HistoryCandle>? minutes)
                    ? [.. minutes.Values.Where(candle => candle.OpenTime + interval <= before).TakeLast(limit)]
                    : [];
                return Task.FromResult(new RecentRead<HistoryCandle>(false, items));
            }
        }

        public Task<RecentRead<HistoryPayment>> Funding(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
        {
            lock (_gate)
            {
                Reads++;
                HistoryPayment[] items = _payments.TryGetValue(instrumentId, out List<HistoryPayment>? payments) ? [.. payments.Where(payment => payment.Time >= from && payment.Time < to)] : [];
                return Task.FromResult(new RecentRead<HistoryPayment>(false, items));
            }
        }

        public Task<RecentRead<HistoryCandle>> ShareCandles(string instrumentId, TradingCalendar calendar, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation)
        {
            throw new NotSupportedException();
        }

        public Task<RecentRead<OpenInterestPoint>> OpenInterest(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation, IReadSteps? steps = null)
        {
            throw new NotSupportedException();
        }

        public Task<RecentRead<LongShortPoint>> LongShortPoints(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
        {
            throw new NotSupportedException();
        }

        public Task<RecentRead<OpenInterestPoint>> OpenInterestPoints(string instrumentId, TimeSpan interval, DateTimeOffset before, int count, CancellationToken cancellation, IReadSteps? steps = null)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<Instrument>> LinearUsdtPerpetuals(CancellationToken cancellation)
        {
            return Task.FromResult<IReadOnlyList<Instrument>>([new Instrument(Id("BTCUSDT"), "BTCUSDT"), new Instrument(Id("ETHUSDT"), "ETHUSDT")]);
        }

        public Task<IReadOnlyList<Instrument>> Shares(IReadOnlyCollection<string> pairs, CancellationToken cancellation)
        {
            return Task.FromResult<IReadOnlyList<Instrument>>([]);
        }

        private static string Id(string symbol)
        {
            return $"bybit:{symbol}";
        }

        private static string Text(decimal value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
