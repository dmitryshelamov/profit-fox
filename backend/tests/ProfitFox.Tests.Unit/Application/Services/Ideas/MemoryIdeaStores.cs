using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Ideas.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Ideas;
using ProfitFox.Domain.ValueObjects.Lists;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Tests.Unit.Application.Services.Ideas;

/// <summary>
///     The ideas in memory (change add-ideas-and-market): an idea of a strategy on a pair, timeframe and candle is one, as the
///     unique index of the database keeps it; a saved idea is kept as the object written.
/// </summary>
public sealed class MemoryIdeaRepository : IIdeaRepository
{
    public List<Idea> Ideas { get; } = [];

    public int Saves { get; private set; }

    /// <summary>
    ///     How many of the next writes of a new idea fail, as a write to a database that is down does (task 18.8).
    /// </summary>
    public int FailingAdds { get; set; }

    /// <summary>
    ///     The events of the pilot of candidates written with the first insert of their ideas (change add-idea-candidate-shadow).
    /// </summary>
    public List<(Idea Idea, CandidateIntake Intake)> Intakes { get; } = [];

    public Task<bool> AddAsync(Idea idea, CancellationToken cancellationToken, CandidateIntake? intake = null)
    {
        if (FailingAdds > 0)
        {
            FailingAdds--;
            throw new InvalidOperationException("the database is down");
        }

        if (Ideas.Any(held => held.StrategyId == idea.StrategyId && held.Symbol == idea.Symbol && held.Timeframe == idea.Timeframe && held.Moment == idea.Moment))
        {
            return Task.FromResult(false);
        }

        Ideas.Add(idea);
        if (intake is not null)
        {
            Intakes.Add((idea, intake));
        }

        return Task.FromResult(true);
    }

    /// <summary>
    ///     How many statements of writing changes went to the store: one a call with ideas (task 18.6).
    /// </summary>
    public List<int> Writes { get; } = [];

    public Task SaveAsync(Idea idea, CancellationToken cancellationToken)
    {
        Saves++;
        Writes.Add(1);
        return Task.CompletedTask;
    }

    public Task SaveAllAsync(IReadOnlyCollection<Idea> ideas, CancellationToken cancellationToken)
    {
        Saves += ideas.Count;
        if (ideas.Count > 0)
        {
            Writes.Add(ideas.Count);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<Idea>> OpenAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<Idea>>([.. Ideas.Where(idea => idea.State == IdeaState.Open)]);
    }

    public Task<Idea?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        return Task.FromResult(Ideas.FirstOrDefault(idea => idea.Id == id));
    }

    public Task<ListPage<Idea>> ListAsync(IdeaListQuery query, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("The lists of ideas are those of the database.");
    }

    public Task<ListPage<IdeaSummary>> SummaryAsync(IdeaListQuery query, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("The summary is that of the database.");
    }

    public Task<IReadOnlyList<IdeaScoreRow>> ScoresAsync(IdeaListQuery query, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("The outcomes by score are those of the database.");
    }

    public Task<(int Open, int Closed)> CountsAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult((Ideas.Count(idea => idea.State == IdeaState.Open), Ideas.Count(idea => idea.State == IdeaState.Closed)));
    }

    public Task<IReadOnlyList<IdeaStrategyCount>> StrategyCountsAsync(IdeaListQuery query, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("The counts by strategy are those of the database.");
    }
}

/// <summary>
///     The snapshot of the market in memory: the last one written.
/// </summary>
public sealed class MemoryMarketPairRepository : IMarketPairRepository
{
    public IReadOnlyList<MarketPair> Pairs { get; private set; } = [];

    public int Writes { get; private set; }

    /// <summary>
    ///     Whether the write of the snapshot fails, as a write to a database that is down does (task 18.8).
    /// </summary>
    public bool Failing { get; set; }

    public Task ReplaceAsync(IReadOnlyList<MarketPair> pairs, CancellationToken cancellationToken)
    {
        if (Failing)
        {
            throw new InvalidOperationException("the database is down");
        }

        Pairs = pairs;
        Writes++;
        return Task.CompletedTask;
    }

    public Task<ListPage<MarketPairRow>> ListAsync(MarketListQuery query, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("The list of the market is that of the database.");
    }

    public Task<MarketPairRow?> FindAsync(string symbol, CancellationToken cancellationToken, DateTimeOffset? pumpSince = null)
    {
        return Task.FromResult(Pairs.FirstOrDefault(pair => pair.Symbol == symbol) is { } pair ? new MarketPairRow(pair, []) : null);
    }

    public Task<FilterCount> CountAsync(IReadOnlyList<FilterCondition> conditions, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("The count is that of the database.");
    }
}

/// <summary>
///     The events of the pump in memory (change add-pump-events, task 3.1): a pair and moment once; a write fails while
///     <see cref="Failing" />.
/// </summary>
public sealed class MemoryPumpEventRepository : IPumpEventRepository
{
    public List<PumpEvent> Events { get; } = [];

    public bool Failing { get; set; }

    public Task AddAsync(IReadOnlyCollection<PumpEvent> events, CancellationToken cancellationToken)
    {
        if (Failing)
        {
            throw new InvalidOperationException("the database is down");
        }

        Events.AddRange(events.Where(pump => !Events.Any(held => held.Symbol == pump.Symbol && held.Moment == pump.Moment)));
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PumpEvent>> LatestAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<PumpEvent>>([.. Events.GroupBy(pump => pump.Symbol).Select(pair => pair.MaxBy(pump => pump.Moment)!)]);
    }

    public Task<IReadOnlyList<PumpEvent>> ListAsync(string symbol, int limit, CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<PumpEvent>>([.. Events.Where(pump => pump.Symbol == symbol).OrderByDescending(pump => pump.Moment).Take(limit)]);
    }
}

/// <summary>
///     The settings of the pump in memory (change add-pump-events, task 3.1): <see cref="Current" /> is what the database
///     holds; a read fails while <see cref="Failing" />.
/// </summary>
public sealed class MemoryPumpSettingsRepository : IPumpSettingsRepository
{
    public PumpSettings Current { get; set; } = PumpSettings.Default;

    public bool Failing { get; set; }

    public Task<PumpSettings> GetAsync(CancellationToken cancellationToken)
    {
        return Failing ? throw new InvalidOperationException("the database is down") : Task.FromResult(Current);
    }

    public Task SaveAsync(PumpSettings settings, CancellationToken cancellationToken)
    {
        Current = settings;
        return Task.CompletedTask;
    }
}

/// <summary>
///     Whether strategies give ideas, in memory.
/// </summary>
public sealed class MemoryStrategyIdeasRepository : IStrategyIdeasRepository
{
    private readonly Dictionary<(Guid, Exchange), StrategyIdeas> _ideas = [];

    public Task<StrategyIdeas?> FindAsync(Guid strategyId, CancellationToken cancellationToken, Exchange exchange = Exchange.Bybit)
    {
        return Task.FromResult(_ideas.GetValueOrDefault((strategyId, exchange)));
    }

    public Task SetAsync(StrategyIdeas ideas, CancellationToken cancellationToken)
    {
        _ideas[(ideas.StrategyId, ideas.Exchange)] = ideas;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<StrategyIdeas>> AllAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<StrategyIdeas>>([.. _ideas.Values]);
    }

    public void Remove(Guid strategyId)
    {
        foreach ((Guid, Exchange) key in _ideas.Keys.Where(key => key.Item1 == strategyId).ToList())
        {
            _ideas.Remove(key);
        }
    }
}

/// <summary>
///     The labels of signals in memory: a text that is on is one of its kind.
/// </summary>
public sealed class MemorySignalLabelRepository : ISignalLabelRepository
{
    private readonly Dictionary<Guid, SignalLabel> _labels = [];

    public Task<SignalLabel?> FindAsync(Guid signalId, CancellationToken cancellationToken)
    {
        return Task.FromResult(_labels.GetValueOrDefault(signalId));
    }

    public Task<bool> SetAsync(SignalLabel label, CancellationToken cancellationToken)
    {
        if (label.Enabled && _labels.Values.Any(held => held.Enabled && held.SignalId != label.SignalId && held.Text == label.Text))
        {
            return Task.FromResult(false);
        }

        _labels[label.SignalId] = label;
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<SignalLabel>> AllAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<SignalLabel>>([.. _labels.Values]);
    }
}

/// <summary>
///     Recent history for the tests: the candles a test gives each pair by its id, closed by the moment asked, or «loading»
///     for a pair a test says is loading; no payments unless given. It records what was asked.
/// </summary>
public sealed class FakeRecentHistory : IRecentHistory
{
    public Dictionary<string, Func<TimeSpan, DateTimeOffset, IReadOnlyList<HistoryCandle>>> Candles { get; } = [];

    public Dictionary<string, List<HistoryPayment>> Payments { get; } = [];

    public HashSet<string> Loading { get; } = [];

    /// <summary>
    ///     The points of open interest a test gives each pair by its id (change add-idea-score).
    /// </summary>
    public Dictionary<string, List<OpenInterestPoint>> Points { get; } = [];

    /// <summary>
    ///     The ids of the pairs whose candles the service refuses, with the message of the refusal (task 18.3).
    /// </summary>
    public Dictionary<string, string> Failing { get; } = [];

    /// <summary>
    ///     The ids of the pairs whose candles do not come in time: the read ends as the timeout of <c>HttpClient</c> ends it,
    ///     by a <see cref="TaskCanceledException" /> while the token of the caller is alive (task 19.2).
    /// </summary>
    public HashSet<string> TimingOut { get; } = [];

    /// <summary>
    ///     The ids of the pairs whose candles the service refuses with this exception (task 19.4).
    /// </summary>
    public Dictionary<string, Exception> Refusing { get; } = [];

    /// <summary>
    ///     The ids of the pairs whose points of open interest the service refuses with this exception (change add-idea-score,
    ///     task 8.6); their candles still come.
    /// </summary>
    public Dictionary<string, Exception> OpenInterestRefusing { get; } = [];

    public List<string> Asked { get; } = [];

    /// <summary>
    ///     While set, a read of the candles of a share waits for it (third round of add-moex-shares, finding N5): a test sees
    ///     how many reads go at once.
    /// </summary>
    public TaskCompletionSource? ShareHold { get; set; }

    private int _shareReads;

    /// <summary>
    ///     The reads of the candles of shares by id and interval (change add-moex-ideas).
    /// </summary>
    public List<(string Id, TimeSpan Interval)> ShareAsked { get; } = [];

    /// <summary>
    ///     How many candles at the start of the history of a share the service tells missing, by id (change add-moex-ideas): a
    ///     quiet share has windows without trades that are covered and missing nothing.
    /// </summary>
    public Dictionary<string, int> ShareMissing { get; } = [];

    /// <summary>
    ///     How many reads of the candles of shares go now.
    /// </summary>
    public int ShareReads => Volatile.Read(ref _shareReads);

    // A read of a share is told apart in «Asked» and takes the candles closed by the moment by their own close time.
    async Task<RecentRead<HistoryCandle>> IRecentHistory.ShareCandles(string instrumentId, TradingCalendar calendar, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation)
    {
        Interlocked.Increment(ref _shareReads);
        try
        {
            if (ShareHold is { } hold)
            {
                await hold.Task.WaitAsync(cancellation);
            }

            lock (ShareAsked)
            {
                ShareAsked.Add((instrumentId, interval));
            }

            RecentRead<HistoryCandle> read = await Read($"share-candles {instrumentId}", instrumentId, interval, before, limit);

            // Every window of a share of the fake has a candle unless the test says how many are missing: what the limit lacks
            // is then history the fake does not reach.
            return read.Loading ? read : read with { Missing = ShareMissing.TryGetValue(instrumentId, out int missing) ? missing : Math.Max(0, limit - read.Items.Count) };
        }
        finally
        {
            Interlocked.Decrement(ref _shareReads);
        }
    }

    Task<RecentRead<HistoryCandle>> IRecentHistory.Candles(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation)
    {
        return Read($"candles {instrumentId}", instrumentId, interval, before, limit);
    }

    private Task<RecentRead<HistoryCandle>> Read(string asked, string instrumentId, TimeSpan interval, DateTimeOffset before, int limit)
    {
        lock (Asked)
        {
            Asked.Add(asked);
        }

        if (Loading.Contains(instrumentId))
        {
            return Task.FromResult(RecentRead<HistoryCandle>.StillLoading);
        }

        if (Failing.TryGetValue(instrumentId, out string? failure))
        {
            throw new HistoryUnavailableException(failure);
        }

        if (Refusing.TryGetValue(instrumentId, out Exception? refusal))
        {
            throw refusal;
        }

        if (TimingOut.Contains(instrumentId))
        {
            throw new TaskCanceledException(
                "The request was canceled due to the configured HttpClient.Timeout of 60 seconds elapsing.",
                new TimeoutException("The operation was canceled."));
        }

        IReadOnlyList<HistoryCandle> candles = Candles.TryGetValue(instrumentId, out Func<TimeSpan, DateTimeOffset, IReadOnlyList<HistoryCandle>>? of) ? of(interval, before) : [];
        return Task.FromResult(new RecentRead<HistoryCandle>(false, [.. candles.Where(candle => (candle.CloseTime ?? candle.OpenTime + interval) <= before).TakeLast(limit)]));
    }

    /// <summary>
    ///     The ids whose payments were asked for, in order (change add-moex-ideas: a share has none to ask for).
    /// </summary>
    public List<string> FundingAsked { get; } = [];

    public Task<RecentRead<HistoryPayment>> Funding(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
    {
        lock (FundingAsked)
        {
            FundingAsked.Add(instrumentId);
        }

        IReadOnlyList<HistoryPayment> payments = Payments.TryGetValue(instrumentId, out List<HistoryPayment>? found) ? found : [];
        return Task.FromResult(new RecentRead<HistoryPayment>(false, [.. payments.Where(payment => payment.Time >= from && payment.Time < to)]));
    }

    public Task<RecentRead<OpenInterestPoint>> OpenInterest(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation, IReadSteps? steps = null)
    {
        return Task.FromResult(new RecentRead<OpenInterestPoint>(false, []));
    }

    // The last point of each interval of the window with its own time, as the service gives them (change add-idea-score).
    public Task<RecentRead<LongShortPoint>> LongShortPoints(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
    {
        throw new NotSupportedException("The ideas read no long/short ratio.");
    }

    public Task<RecentRead<OpenInterestPoint>> OpenInterestPoints(string instrumentId, TimeSpan interval, DateTimeOffset before, int count, CancellationToken cancellation, IReadSteps? steps = null)
    {
        lock (Asked)
        {
            Asked.Add($"open-interest {instrumentId}");
        }

        if (Loading.Contains(instrumentId))
        {
            return Task.FromResult(RecentRead<OpenInterestPoint>.StillLoading);
        }

        if (OpenInterestRefusing.TryGetValue(instrumentId, out Exception? refusal))
        {
            throw refusal;
        }

        long step = interval.Ticks;
        var to = new DateTimeOffset(before.UtcTicks / step * step, TimeSpan.Zero);
        DateTimeOffset from = to - (interval * count);
        IEnumerable<OpenInterestPoint> points = Points.GetValueOrDefault(instrumentId) ?? [];
        return Task.FromResult(new RecentRead<OpenInterestPoint>(false, [
            .. points
                .Where(point => point.Time >= from && point.Time < to)
                .GroupBy(point => point.Time.UtcTicks / step)
                .Select(group => group.MaxBy(point => point.Time)!)
                .OrderBy(point => point.Time)
        ]));
    }
}

/// <summary>
///     The enabled strategies and labels with their latest versions from the stores in memory, without reading a graph
///     (task 18.13).
/// </summary>
public sealed class MemoryIdeaSourceRepository(
    ProfitFox.Tests.Unit.Application.Commands.Strategies.MemoryStrategyRepository strategies,
    ProfitFox.Tests.Unit.Application.Commands.Signals.MemorySignalRepository signals,
    MemoryStrategyIdeasRepository enabled,
    MemorySignalLabelRepository labels) : IIdeaSourceRepository
{
    public async Task<IdeaSources> SourcesAsync(CancellationToken cancellationToken)
    {
        StrategyIdeas[] on = [.. (await enabled.AllAsync(cancellationToken)).Where(item => item.Enabled && item.Timeframes.Count > 0)];
        var marked = (await labels.AllAsync(cancellationToken)).Where(label => label.Enabled).ToDictionary(label => label.SignalId);
        return new IdeaSources(
            [.. strategies.Documents.SelectMany(strategy => on.Where(item => item.StrategyId == strategy.Id).Select(item => new StrategySource(strategy.Id, strategy.Name, strategy.Version, item.Timeframes, item.Exchange)))],
            [.. signals.Documents.Where(signal => marked.ContainsKey(signal.Id)).Select(signal => new LabelSource(signal.Id, signal.Name, signal.Version, marked[signal.Id].Text, marked[signal.Id].Timeframe))]);
    }
}
