using System.Collections.Concurrent;
using System.Globalization;

using Microsoft.Extensions.Logging;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Ports.MarketData.Feed;
using ProfitFox.Application.Services.Candidates;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Ideas.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Execution;
using ProfitFox.Domain.Services.Graph;
using ProfitFox.Domain.Services.Ideas;
using ProfitFox.Domain.Services.Signals;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Execution;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.Trades;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Application.Services.Ideas;

/// <summary>
///     The scanner of ideas (change add-ideas-and-market, design.md, decisions 3–8): the market book fed by the live feeds,
///     the enabled strategies and labels run on the closed candles of every warmed pair, the open ideas walked minute by
///     minute to their outcome, and the snapshot of the market written after every closed minute. One reader drives it:
///     <see cref="ApplyAsync" /> for each event of the feed, <see cref="TickAsync" /> after them and when the feed is quiet.
///     Only the reading of warm-up history runs in the background. Candles that closed before the scanner started give no
///     ideas, and neither do the orders of the candles of a warm-up.
///     <para>
///         With a trading calendar (third round of add-moex-shares, finding N5), the close of the main session before is read
///         from history once for each share the feed brings no minute of that session for — after a restart at the weekend
///         the feed catches up 24 hours and Friday is older — and put into the book as the close the changes of the snapshot
///         are counted against. The reads go under the limit of the warm-ups, behind them, and one that is still loading or
///         fails is asked again after <see cref="ScannerSettings.WarmupRetry" />; the pairs wait for none of it.
///     </para>
///     <para>
///         Fourth round, findings N5 and N7: a pass awaits nothing of the shares — the calendar is asked in the background and
///         its answer comes through a queue, as the closes do. The pause before a close is asked again doubles up to
///         <see cref="ScannerSettings.ShareCloseRetryLimit" />, a share whose read failed
///         <see cref="ScannerSettings.ShareCloseFailures" /> times is given up until the set of shares changes, and the reasons
///         of the shares are remembered apart from those of the warm-ups of the pairs.
///     </para>
///     <para>
///         Change add-moex-ideas (design.md, decisions 2, 4, 6 and 10): a strategy enabled on the shares runs on the set of
///         shares as a run of its own — its candles are those of the windows of the calendar from the start of the main
///         session, its boundaries are the ends of those windows, closed by the minutes of the feed of shares alone or by its
///         silence (<see cref="ScannerSettings.ShareCloseWait" />), and its warm-up counts the candles of the main session.
///         The ideas of shares walk the minutes of the main session in the trading time and with the costs of a share; a hole
///         or an idle bench excludes them only when the main session traded in it. The pairs go as before.
///     </para>
/// </summary>
public sealed class IdeaScanner
{
    private static readonly TimeSpan OneMinute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CatchUp = TimeSpan.FromHours(24);

    // How much later than a day before the start the whole catch-up of the feed may begin: the feed subscribes a moment
    // after the start.
    private static readonly TimeSpan CatchUpMargin = TimeSpan.FromMinutes(5);

    // How far the live feed has to be past a moment for a pair with no minute up to it to count as having had no trades
    // then (task 18.10): a minute of another pair may come before the last one of this pair. Not while the feed catches
    // up (task 19.9): a catch-up told in batches by pair is far past the moment before the minutes of the pair come.
    private static readonly TimeSpan PairWait = TimeSpan.FromMinutes(2);

    // How many reasons of failed warm-ups the scanner remembers having told within the minute (task 19.4); the reasons of
    // the shares have a memory of the same size of their own.
    private const int LoggedReasons = 64;

    private readonly IRecentHistory _history;
    private readonly IIdeaRepository _ideas;
    private readonly IMarketPairRepository _market;
    private readonly IdeaLibrary _library;
    private readonly TimeProvider _time;
    private readonly ScannerSettings _settings;
    private readonly IdeasSettings _burst;
    private readonly TradeCosts _costs = TradeCosts.Default;

    // The costs of an idea of a share (change add-moex-ideas, design.md, decision 4): those of a backtest of shares.
    private readonly TradeCosts _shareCosts;

    // The last boundary of each timeframe of the shares computed: the end of a window of the calendar.
    private readonly Dictionary<TimeSpan, DateTimeOffset> _shareBoundaries = [];

    // The holes of the feed of shares told before the calendar came: looked at once it is known.
    private readonly List<FeedGap> _shareGaps = [];

    // The keys of the runs on shares whose graph is not computed on shares, told once each.
    private readonly HashSet<string> _notOnShares = new HashSet<string>(StringComparer.Ordinal);
    private readonly SemaphoreSlim _parallel;
    private readonly ConcurrentQueue<Warmup> _warmed = new ConcurrentQueue<Warmup>();

    // The warm-ups read whose candles at the join the book has not closed yet (task 19.3): taken again on every pass.
    private readonly List<Warmup> _joining = [];
    private readonly List<Task> _fetching = [];
    private readonly Dictionary<string, Slot> _slots = new Dictionary<string, Slot>(StringComparer.Ordinal);
    private readonly Dictionary<TimeSpan, DateTimeOffset> _boundaries = [];
    private readonly HashSet<Idea> _dirty = [];
    private readonly List<Idea> _pending = [];

    // The ideas that closed after the last boundary of their timeframe the scanner computed (task 26.1): while the feed
    // catches up, the minutes run ahead of the boundaries, and the rule of one open idea still has to see them there.
    private readonly List<Idea> _ended = [];

    // The orders of a close at which an idea of the strategy on the pair and timeframe was still open with its minute of the
    // close not known yet (task 27.1), each as the idea it gives and the idea that holds it: a backtest takes the order when
    // the holding one exits in that minute.
    private readonly List<Held> _held = [];

    // The calendar of the shares; null — the closes of the shares are not read.
    private readonly ITradingCalendarProvider? _calendars;

    // The pilot of the shadow selection (change add-idea-candidate-shadow); null or disabled — the ideas are written as before.
    private readonly CandidatePilot? _candidates;

    // The detector of the pump (change add-pump-events, design.md, decisions 1, 5 and 8), its store and its settings; without
    // a store no event is raised. The events found wait here for the next write.
    private readonly PumpDetector _pump = new PumpDetector();
    private readonly IPumpEventRepository? _pumpEvents;
    private readonly IPumpSettingsRepository? _pumpSettings;
    private readonly List<PumpEvent> _pumpsFound = [];

    // The shares of the set whose close of the session before is still to be settled, by ticker, and the reads that ended.
    private readonly Dictionary<string, ShareClose> _closes = new Dictionary<string, ShareClose>(StringComparer.Ordinal);
    private readonly ConcurrentQueue<CloseRead> _closesRead = new ConcurrentQueue<CloseRead>();

    // The calendar of the shares (fourth round, finding N5): the read under way, the answers that came, the last calendar
    // taken and when. The pass looks only at what came.
    private readonly ConcurrentQueue<CalendarRead> _calendarsRead = new ConcurrentQueue<CalendarRead>();
    private Task? _calendarReading;
    private TradingCalendar? _calendar;
    private DateTimeOffset _calendarAt;

    private readonly ILogger? _logger;
    private readonly Dictionary<string, DateTimeOffset> _logged = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);

    // The reasons of the shares told within the minute (fourth round, finding N7): a memory of their own, so they do not push
    // the reasons of the warm-ups of the pairs out and make those warnings more frequent.
    private readonly Dictionary<string, DateTimeOffset> _shareLogged = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
    private string? _lastFailure;
    private Dictionary<string, string> _pairs = new Dictionary<string, string>(StringComparer.Ordinal);
    private IReadOnlyList<Instrument> _shares = [];

    // The shares of the set by ticker, with their terms (change add-moex-ideas).
    private Dictionary<string, Instrument> _shareSet = new Dictionary<string, Instrument>(StringComparer.Ordinal);
    private Dictionary<string, string> _shareIds = new Dictionary<string, string>(StringComparer.Ordinal);

    // The open time of the newest closed minute the feed of shares told, and whether that feed is live: it is not catching
    // up after a new subscription, so a silence after a boundary closes it.
    private DateTimeOffset? _lastShareMinute;
    private bool _shareLive;

    // Whether the open ideas of shares were looked at for the time the bench did not keep the live data.
    private bool _shareHolesChecked;
    private List<Idea> _open = [];
    private DateTimeOffset _started;
    private DateTimeOffset? _reconciled;
    private DateTimeOffset? _snapshotMinute;
    private bool _gap;

    // Whether the feed is live: it went quiet with its newest minute recent, so its catch-up is over (task 19.9).
    private bool _live;

    // Whether the feed has been silent for longer than the limit since ideas last counted without a break (task 24.1).
    private bool _silent;

    // Since when the pairs warm up and how many of them were warm then; null while every pair is warm.
    private DateTimeOffset? _warmingSince;
    private int _warmedThen;

    public IdeaScanner(
        MarketBook book,
        IRecentHistory history,
        IIdeaRepository ideas,
        IMarketPairRepository market,
        IdeaLibrary library,
        TimeProvider time,
        ScannerSettings settings,
        IdeasSettings burst,
        ILogger? logger = null,
        ITradingCalendarProvider? calendars = null,
        ShareCosts? shareCosts = null,
        CandidatePilot? candidates = null,
        IPumpEventRepository? pumpEvents = null,
        IPumpSettingsRepository? pumpSettings = null)
    {
        _logger = logger;
        _shareCosts = TradeCosts.For(MarketExchange.TInvest, shareCosts ?? ShareCosts.Default);
        _calendars = calendars;
        _candidates = candidates;
        _pumpEvents = pumpEvents;
        _pumpSettings = pumpSettings;
        Book = book;
        _history = history;
        _ideas = ideas;
        _market = market;
        _library = library;
        _time = time;
        _settings = settings;
        _burst = burst;
        _parallel = new SemaphoreSlim(Math.Max(1, settings.WarmupParallelism));
    }

    public MarketBook Book { get; }

    /// <summary>
    ///     The settings the detector of the pump looks at the minutes with (change add-pump-events).
    /// </summary>
    public PumpSettings PumpSettings => _pump.Settings;

    /// <summary>
    ///     Since when ideas are counted without a break: the start of the scanner once the feed caught up, or the end of
    ///     the last hole or silence; null while the feed catches up, and while it has told no minute for longer than
    ///     <see cref="ScannerSettings.FeedSilence" /> (task 24.1).
    /// </summary>
    public DateTimeOffset? LiveSince { get; private set; }

    /// <summary>
    ///     How many instruments of the sets every enabled strategy and label of their exchange is warmed up on, and how many
    ///     instruments there are: the pairs, and the shares while a strategy is enabled on them (change add-moex-ideas,
    ///     design.md, decision 8).
    /// </summary>
    public (int Warmed, int Pairs) Progress
    {
        get
        {
            Run[] runs = [.. _slots.Values.Select(slot => slot.Current)];
            Run[] pairRuns = [.. runs.Where(run => run.Exchange == MarketExchange.Bybit)];
            int warmed = _pairs.Keys.Count(symbol => pairRuns.All(run => run.Pairs.TryGetValue(symbol, out PairState? state) && state.State == WarmState.Warm));
            if (!SharesOn)
            {
                return (warmed, _pairs.Count);
            }

            Run[] shareRuns = [.. runs.Where(run => run.Exchange == MarketExchange.TInvest)];
            warmed += _shareSet.Keys.Count(symbol => shareRuns.All(run => run.Pairs.TryGetValue(symbol, out PairState? state) && state.State == WarmState.Warm));
            return (warmed, _pairs.Count + _shareSet.Count);
        }
    }

    /// <summary>
    ///     Whether a strategy is enabled on the shares: the shares warm up and count among the instruments.
    /// </summary>
    public bool SharesOn => _slots.Values.Any(slot => slot.Current.Exchange == MarketExchange.TInvest && slot.Current.Strategy is not null);

    /// <summary>
    ///     The fewest candles a warm-up of a share got on each timeframe of the shares, among the shares warmed up (change
    ///     add-moex-ideas, design.md, decision 10): fewer than <see cref="ScannerSettings.WarmupCandles" /> when the history of
    ///     shares is shorter.
    /// </summary>
    public IReadOnlyDictionary<TimeSpan, int> ShareWarmup
    {
        get
        {
            Dictionary<TimeSpan, int> fewest = [];
            foreach (Run run in _slots.Values.Select(slot => slot.Current).Where(run => run.Exchange == MarketExchange.TInvest && run.Strategy is not null))
            {
                foreach (PairState state in run.Pairs.Values.Where(state => state.State == WarmState.Warm && state.Received is not null))
                {
                    fewest[run.Timeframe] = fewest.TryGetValue(run.Timeframe, out int known) ? Math.Min(known, state.Received!.Value) : state.Received!.Value;
                }
            }

            return fewest;
        }
    }

    /// <summary>
    ///     The trading of the shares now (change add-moex-ideas, design.md, decision 8): whether the main session goes, the
    ///     start of the next one when the schedule knows it, and whether the feed of shares is silent within the session for
    ///     longer than <see cref="ScannerSettings.FeedSilence" />. Null while no strategy is enabled on the shares or the
    ///     calendar was never read.
    /// </summary>
    public (bool Open, DateTimeOffset? NextOpen, bool Silent)? ShareTrading(DateTimeOffset now)
    {
        if (!SharesOn || _calendar is not { } calendar)
        {
            return null;
        }

        bool open = calendar.Contains(now);
        DateTimeOffset? next = open ? null : calendar.NextOpen(now);
        bool silent = false;
        if (open && _settings.FeedSilence > TimeSpan.Zero && calendar.SessionOf(TradingCalendar.DayOf(now)) is { } session)
        {
            DateTimeOffset heard = _lastShareMinute is { } last && last + OneMinute > session.Start ? last + OneMinute : session.Start;
            silent = now - heard > _settings.FeedSilence;
        }

        return (open, next, silent);
    }

    /// <summary>
    ///     The warm-up as <see cref="Progress" /> counts it, and how long it has still to go at the speed it went since it
    ///     began: the pairs left by the pairs warmed per unit of time. Null while no pair warmed since it began, and when every
    ///     pair is warm. A warm-up begins at the start of the scanner, and again when the warmed pairs drop — a new strategy
    ///     or version — or come short of all after they were all warm.
    /// </summary>
    public (int Warmed, int Pairs, TimeSpan? Left) WarmupProgress()
    {
        (int warmed, int pairs) = Progress;
        DateTimeOffset now = _time.GetUtcNow();
        if (pairs == 0 || warmed >= pairs)
        {
            _warmingSince = null;
            return (warmed, pairs, null);
        }

        if (_warmingSince is not { } since || warmed < _warmedThen)
        {
            _warmingSince = now;
            _warmedThen = warmed;
            return (warmed, pairs, null);
        }

        int done = warmed - _warmedThen;
        TimeSpan spent = now - since;
        return done > 0 && spent > TimeSpan.Zero ? (warmed, pairs, spent * ((double)(pairs - warmed) / done)) : (warmed, pairs, null);
    }

    /// <summary>
    ///     How many pairs of the set the last warm-up read of some enabled strategy or label failed on, and the last reason
    ///     (task 18.3); null while none failed.
    /// </summary>
    public (int Failed, string? Reason) Failures
    {
        get
        {
            Run[] runs = [.. _slots.Values.Select(slot => slot.Current)];
            int failed = _pairs.Keys.Count(symbol => runs.Any(run => run.Exchange == MarketExchange.Bybit && run.Pairs.TryGetValue(symbol, out PairState? state) && state.Failure is not null))
                         + _shareSet.Keys.Count(symbol => runs.Any(run => run.Exchange == MarketExchange.TInvest && run.Pairs.TryGetValue(symbol, out PairState? state) && state.Failure is not null));
            return (failed, failed > 0 ? _lastFailure : null);
        }
    }

    /// <summary>
    ///     The open ideas the scanner walks.
    /// </summary>
    public IReadOnlyList<Idea> Open => _open;

    /// <summary>
    ///     Where the feed is to catch up from: null for the whole day the feed holds, counted when it subscribes (task 18.9),
    ///     or the minute an open idea was counted up to when that is further back, so the feed tells the hole it cannot catch
    ///     up.
    /// </summary>
    public DateTimeOffset? CatchUpFrom
    {
        get
        {
            DateTimeOffset? from = null;
            DateTimeOffset day = _started - CatchUp + CatchUpMargin;
            // An idea of a share is looked at against the trading time once the calendar is known (change add-moex-ideas):
            // the night and the weekend before the day the feed catches up are no hole of it.
            foreach (Idea idea in _open.Where(idea => idea.Exchange == MarketExchange.Bybit))
            {
                DateTimeOffset progress = idea.ComputedUntil is { } until ? until : idea.Moment;
                if (progress < day && (from is null || progress < from))
                {
                    from = progress;
                }
            }

            return from;
        }
    }

    /// <summary>
    ///     Starts the scanner now: the open ideas are read to be walked on, and the detector of the pump takes its settings and
    ///     the last event of each pair (change add-pump-events, design.md, decision 5).
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _started = _time.GetUtcNow();
        _warmingSince = _started;
        _warmedThen = 0;
        _open = [.. await _ideas.OpenAsync(cancellationToken)];
        if (_pumpSettings is not null)
        {
            _pump.Use(await _pumpSettings.GetAsync(cancellationToken));
        }

        if (_pumpEvents is not null)
        {
            _pump.Remember(await _pumpEvents.LatestAsync(cancellationToken));
        }
    }

    public Task ApplyAsync(MarketEvent item, CancellationToken cancellationToken)
    {
        // A minute of a share outside the main session of a day the calendar knows is none of the data (change add-moex-ideas,
        // design.md, decision 4): the feed tells none, and an idea of a share never sees one.
        if (item is LiveMinute { Closed: true } told && Book.IsShare(told.Symbol) && _calendar is { } known && known.Knows(TradingCalendar.DayOf(told.OpenTime))
            && !known.Contains(told.OpenTime))
        {
            return Task.CompletedTask;
        }

        Book.Apply(item);
        switch (item)
        {
            case LiveMinute { Closed: true } minute when Book.IsShare(minute.Symbol):
                _lastShareMinute = _lastShareMinute is { } newest && newest >= minute.OpenTime ? newest : minute.OpenTime;
                break;
            case LiveMinute { Closed: true } minute when _pumpEvents is not null:
                // A minute of the catch-up raises its event with its own moment (change add-pump-events, spec «События при
                // догоне»); the event waits for the next write.
                if (_pump.Look(Book, minute) is { } pump)
                {
                    _pumpsFound.Add(pump);
                    _logger?.LogInformation(
                        "The pump of {Symbol} at {Moment:O}: +{Rise} % to {Price} on {Turnover} USDT over the window.",
                        pump.Symbol,
                        pump.Moment,
                        decimal.Round(pump.Rise * 100, 1).ToString(CultureInfo.InvariantCulture),
                        pump.Price.ToString(CultureInfo.InvariantCulture),
                        decimal.Round(pump.Turnover).ToString(CultureInfo.InvariantCulture));
                }

                break;
            case MarketPairs listed:
                _pairs = listed.Pairs.ToDictionary(pair => pair.Symbol, pair => pair.Id, StringComparer.Ordinal);
                _shareSet = listed.Shares.DistinctBy(share => share.Symbol, StringComparer.Ordinal).ToDictionary(share => share.Symbol, StringComparer.Ordinal);
                _shareIds = _shareSet.ToDictionary(share => share.Key, share => share.Value.Id, StringComparer.Ordinal);
                // A share leaves the ideas only when the set of shares is told and does not hold it (change add-moex-ideas).
                foreach (Idea idea in _open.Where(idea => idea.State == IdeaState.Open
                                                          && (idea.Exchange == MarketExchange.Bybit ? !_pairs.ContainsKey(idea.Symbol) : _shareSet.Count > 0 && !_shareSet.ContainsKey(idea.Symbol))))
                {
                    IdeaCycle.Exclude(idea, IdeaCycle.Delisted);
                    _dirty.Add(idea);
                }

                foreach (Run run in Runs())
                {
                    foreach (string symbol in run.Pairs.Keys.Where(symbol => !SymbolsOf(run.Exchange).ContainsKey(symbol)).ToList())
                    {
                        Forget(run, symbol);
                    }
                }

                // A share new to the set has the close of its session before to settle, once; one that left has none.
                foreach (string gone in _closes.Keys.Where(symbol => listed.Shares.All(share => share.Symbol != symbol)).ToList())
                {
                    _closes.Remove(gone);
                }

                // A change of the set of shares (fourth round, finding N7) asks the shares given up again, from the first pause.
                if (!listed.Shares.SequenceEqual(_shares))
                {
                    _shares = [.. listed.Shares];
                    foreach (ShareClose close in _closes.Values.Where(close => close.State == CloseState.GivenUp))
                    {
                        close.State = CloseState.Waiting;
                        close.Attempts = 0;
                        close.Failures = 0;
                        close.RetryAt = DateTimeOffset.MinValue;
                    }
                }

                foreach (Instrument share in listed.Shares)
                {
                    _closes.TryAdd(share.Symbol, new ShareClose(share.Id));
                }

                break;
            case FeedResubscribed { Feed: FeedNames.ShareMinutes }:
                // The feed of the shares (change add-moex-shares) says nothing of the pairs; it catches up until it is quiet.
                _shareLive = false;
                break;
            case FeedGap { Feed: FeedNames.ShareMinutes } shareGap:
                // A hole of the feed of shares excludes the ideas of shares only when the main session traded in it (change
                // add-moex-ideas, design.md, decision 4); it is looked at once the calendar is known.
                _shareLive = false;
                if (_calendar is { } calendar)
                {
                    ExcludeByHole(calendar, shareGap.From, shareGap.Until);
                }
                else
                {
                    _shareGaps.Add(shareGap);
                }

                break;
            case FeedResubscribed:
                // A new subscription after a break (task 26.2) replays the minutes from a little before the last one, by minute
                // and within a minute by pair: a catch-up, until the feed goes quiet again. A break shorter than the limit of
                // silence is no break of the ideas, so since when they count is kept.
                _live = false;
                break;
            case FeedGap gap:
                _gap = true;
                _live = false;
                LiveSince = null;
                foreach (Idea idea in _open.Where(idea => idea.State == IdeaState.Open && idea.Exchange == MarketExchange.Bybit))
                {
                    DateTimeOffset progress = idea.ComputedUntil is { } until ? until + OneMinute : idea.Moment;
                    if (progress < gap.Until && gap.From < End(idea))
                    {
                        IdeaCycle.Exclude(idea, IdeaCycle.NoData);
                        _dirty.Add(idea);
                    }
                }

                break;
        }

        return Task.CompletedTask;
    }

    /// <summary>
    ///     Does what the clock and the book allow: looks at the enabled strategies again when it is time, warms the new
    ///     pairs up, computes the candles that closed, walks the open ideas and writes the snapshot of the market.
    /// </summary>
    public async Task TickAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        if (_reconciled is null || now - _reconciled >= _settings.ReconcileInterval)
        {
            await ReconcileAsync(cancellationToken);
            // The settings of the pump are read again with the strategies (change add-pump-events, design.md, decision 8): a
            // failed read keeps those before and touches no idea.
            await Guarded("the pump settings", ReadPumpSettingsAsync, cancellationToken);
            _reconciled = now;
        }

        KeepCalendar(now, cancellationToken);
        WarmUp(now, cancellationToken);
        ApplyWarmups(now);
        ReadCloses(now, cancellationToken);
        ApplyCloses(now);
        Walk(now);
        Release();
        Boundaries(now);
        // The writes go one by one, each on its own (task 18.8): a failed snapshot does not stop the ideas, and the ideas of
        // a candle wait for the database rather than go.
        await Guarded("the new ideas", WritePendingAsync, cancellationToken);
        await Guarded("the pump events", WritePumpsAsync, cancellationToken);
        Walk(now);
        Release();
        await Guarded("the snapshot of the market", SnapshotAsync, cancellationToken);
        await Guarded("the open ideas", SaveAsync, cancellationToken);
        if (Book.LastMinute is not { } last)
        {
            return;
        }

        if (LiveSince is null && last + OneMinute >= now - TimeSpan.FromMinutes(2))
        {
            LiveSince = _gap ? now : _started;
            if (_silent)
            {
                _silent = false;
                _logger?.LogInformation("The feed told the minutes again up to {Last:O}; ideas count without a break since {Since:O}.", last, now);
            }
        }
        else if (_settings.FeedSilence > TimeSpan.Zero && LiveSince is not null && now - (last + OneMinute) > _settings.FeedSilence)
        {
            // The feed told no minute for longer than the limit (task 24.1): no candle closes, and ideas are not counted
            // without a break. The minutes it catches up when it is back come as a catch-up: the pairs wait for their own
            // minutes until it is live again, and ideas count without a break since then. A limit of zero or less switches
            // the watch off, as it does for the feed (task 25.2).
            LiveSince = null;
            _live = false;
            _gap = true;
            _silent = true;
            _logger?.LogWarning(
                "The feed told no minute after {Last:O} for {Silence}; ideas are not counted until it comes back.",
                last,
                (now - (last + OneMinute)).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture));
        }
    }

    /// <summary>
    ///     The feed told nothing for a while before this pass (task 19.9): with its newest minute recent, its catch-up is over
    ///     and it is live, so a pair with no minute up to a moment had no trades then once the feed is two minutes past it.
    ///     Until then, and again after a hole, the time and the payments of an idea wait for the minutes of its pair.
    /// </summary>
    public void Quiet()
    {
        DateTimeOffset now = _time.GetUtcNow();
        if (Book.LastMinute is { } last && last + OneMinute >= now - PairWait)
        {
            _live = true;
        }

        // The feed of shares is live once it is quiet with its newest minute recent, or outside the main session, when it
        // has nothing to tell (change add-moex-ideas).
        if ((_lastShareMinute is { } share && share + OneMinute >= now - PairWait) || (_calendar is { } calendar && !calendar.Contains(now - PairWait)))
        {
            _shareLive = true;
        }
    }

    /// <summary>
    ///     Waits for the warm-up reads under way; a test drives the scanner with it.
    /// </summary>
    public async Task WarmupsReadAsync()
    {
        Task[] fetching;
        lock (_fetching)
        {
            fetching = [.. _fetching];
        }

        await Task.WhenAll(fetching);
    }

    private IEnumerable<Run> Runs()
    {
        foreach (Slot slot in _slots.Values)
        {
            yield return slot.Current;
            if (slot.Previous is { } previous)
            {
                yield return previous;
            }
        }
    }

    // The enabled strategies and labels as they are now: a new version is warmed up while the former one goes on giving
    // ideas on the pairs the new one is not warm on yet; a strategy or a label that is off goes. Only a new slot or a new
    // version gets a run with its executor (task 18.13): a pass without a change builds nothing.
    private async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        (IReadOnlyList<StrategyRunSpec> strategies, IReadOnlyList<LabelRunSpec> labels) = await _library.CurrentAsync(cancellationToken);
        var wanted = new Dictionary<string, (string Key, Func<Run> Create)>(StringComparer.Ordinal);
        string[] shareSymbols = [.. _shareSet.Keys];
        bool onShares = false;
        foreach (StrategyRunSpec spec in strategies)
        {
            bool share = spec.Exchange == MarketExchange.TInvest;
            if (share && !ComputedOnShares(spec.Key, spec.Name, spec.Strategy.Graph, shareSymbols))
            {
                continue;
            }

            onShares |= share;
            wanted[share ? $"s:{spec.Id}:{spec.Timeframe.Ticks}:tinvest" : $"s:{spec.Id}:{spec.Timeframe.Ticks}"] = (spec.Key, () => new Run(spec.Key, spec.Timeframe, StrategyGraph.NamedPairs(spec.Strategy.Graph))
            {
                Strategy = spec,
                Executor = new StrategyExecutor(spec.Strategy),
                OpenInterest = !share && GraphNeeds.OpenInterest(spec.Strategy.Graph),
                Exchange = spec.Exchange
            });
        }

        foreach (LabelRunSpec spec in labels)
        {
            wanted[$"l:{spec.SignalId}"] = (spec.Key, () => new Run(spec.Key, spec.Timeframe, StrategyGraph.NamedPairs(spec.Signal.Graph))
            {
                Label = spec,
                Signals = new SignalExecutor(spec.Signal),
                OpenInterest = GraphNeeds.OpenInterest(spec.Signal.Graph)
            });

            // A label is computed on the shares too while a strategy is enabled on them and its graph is computed on shares
            // (change add-moex-ideas, design.md, decision 6; spec idea-labels «Метка на идее акции»), its 1d included.
            if (onShares && ShareGraphs.Check(spec.Signal.Graph, shareSymbols).Count == 0)
            {
                wanted[$"l:{spec.SignalId}:tinvest"] = (spec.Key, () => new Run(spec.Key, spec.Timeframe, StrategyGraph.NamedPairs(spec.Signal.Graph))
                {
                    Label = spec,
                    Signals = new SignalExecutor(spec.Signal),
                    Exchange = MarketExchange.TInvest
                });
            }
        }

        foreach (string slot in _slots.Keys.Where(slot => !wanted.ContainsKey(slot)).ToList())
        {
            _slots.Remove(slot);
        }

        foreach ((string key, (string runKey, Func<Run> create)) in wanted)
        {
            if (!_slots.TryGetValue(key, out Slot? slot))
            {
                _slots[key] = new Slot(create());
            }
            else if (slot.Current.Key != runKey)
            {
                _slots[key] = new Slot(create()) { Previous = slot.Current.Pairs.Values.Any(pair => pair.State == WarmState.Warm) ? slot.Current : slot.Previous };
            }
            else if (slot.Previous is not null && SymbolsOf(slot.Current.Exchange).Keys.All(symbol => slot.Current.Pairs.TryGetValue(symbol, out PairState? state) && state.State == WarmState.Warm))
            {
                // The new version is warm on every pair: the former one is done.
                _slots[key] = new Slot(slot.Current);
            }
        }
    }

    // Whether the graph of a version enabled on the shares is computed on them (spec strategy-ideas «Исполнение включённой
    // стратегии на акциях»): one that is not gives no idea of a share, and the journal says so once for the version.
    private bool ComputedOnShares(string key, string name, Domain.ValueObjects.Graph.GraphDefinition graph, IReadOnlyCollection<string> shares)
    {
        List<Domain.ValueObjects.Graph.GraphError> errors = ShareGraphs.Check(graph, shares);
        if (errors.Count == 0)
        {
            return true;
        }

        if (_notOnShares.Add(key))
        {
            _logger?.LogWarning("The strategy {Strategy} is enabled on the shares, but its version is not computed on shares and gives no ideas of shares: {Errors}", name, string.Join("; ", errors.Select(error => error.Reason)));
        }

        return false;
    }

    // The instruments of the set of an exchange by symbol: the pairs by their ids, the shares by theirs.
    private IReadOnlyDictionary<string, string> SymbolsOf(MarketExchange exchange)
    {
        return exchange == MarketExchange.TInvest ? _shareIds : _pairs;
    }

    // Starts the reading of the history of every pair a run is not warm on yet, pair after pair: all the runs of a pair are
    // read before the next pair, so the pairs warm up one by one and the progress counts them evenly. The runs of a pair on
    // one timeframe share one read of its candles, payments and named pairs: the strategies of a timeframe ask the same.
    private void WarmUp(DateTimeOffset now, CancellationToken cancellationToken)
    {
        Run[] runs = [.. _slots.Values.Select(slot => slot.Current).Where(run => run.Exchange == MarketExchange.Bybit)];
        foreach ((string symbol, string instrument) in _pairs)
        {
            foreach (IGrouping<TimeSpan, Run> timeframe in runs.Where(run => ToRead(run, symbol, now)).GroupBy(run => run.Timeframe))
            {
                Run[] reading = [.. timeframe];
                foreach (Run run in reading)
                {
                    PairState state = run.Pairs.TryGetValue(symbol, out PairState? known) ? known : new PairState();
                    run.Pairs[symbol] = state;
                    state.State = WarmState.Reading;
                }

                Task read = ReadWarmupAsync(reading, timeframe.Key, symbol, instrument, now, cancellationToken);
                lock (_fetching)
                {
                    _fetching.Add(read);
                }
            }
        }

        WarmUpShares(runs, now, cancellationToken);
        lock (_fetching)
        {
            _fetching.RemoveAll(task => task.IsCompleted);
        }
    }

    // The shares warm up after the pairs (change add-moex-ideas, design.md, decision 10): once no pair is read or still to
    // be read, under the same limit of reads at once, with the candles of the main session the calendar counts.
    private void WarmUpShares(Run[] pairRuns, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Run[] runs = [.. _slots.Values.Select(slot => slot.Current).Where(run => run.Exchange == MarketExchange.TInvest)];
        if (runs.Length == 0 || _calendar is not { } calendar
            || _pairs.Keys.Any(symbol => pairRuns.Any(run => !run.Pairs.TryGetValue(symbol, out PairState? state) || state.State == WarmState.Reading)))
        {
            return;
        }

        foreach ((string symbol, string instrument) in _shareIds)
        {
            foreach (IGrouping<TimeSpan, Run> timeframe in runs.Where(run => ToRead(run, symbol, now)).GroupBy(run => run.Timeframe))
            {
                Run[] reading = [.. timeframe];
                foreach (Run run in reading)
                {
                    PairState state = run.Pairs.TryGetValue(symbol, out PairState? known) ? known : new PairState();
                    run.Pairs[symbol] = state;
                    state.State = WarmState.Reading;
                }

                Task read = ReadShareWarmupAsync(reading, timeframe.Key, symbol, instrument, calendar, now, cancellationToken);
                lock (_fetching)
                {
                    _fetching.Add(read);
                }
            }
        }
    }

    // The warm-up of a share: the last candles of the main session and those of the shares the graph names, without
    // payments and points of open interest (spec market-live-feed «Прогрев акции»). A read still loading waits for the retry
    // and is no failure.
    private async Task ReadShareWarmupAsync(IReadOnlyList<Run> runs, TimeSpan timeframe, string symbol, string instrument, TradingCalendar calendar, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await _parallel.WaitAsync(cancellationToken);
        try
        {
            RecentRead<HistoryCandle> candles = await _history.ShareCandles(instrument, calendar, timeframe, now, _settings.WarmupCandles, cancellationToken);
            if (candles.Loading)
            {
                foreach (Run run in runs)
                {
                    _warmed.Enqueue(new Warmup(run, symbol, Loading: true, [], [], null));
                }

                return;
            }

            var named = new Dictionary<string, IReadOnlyList<HistoryCandle>>(StringComparer.Ordinal);
            foreach (string share in runs.SelectMany(run => run.Named).Distinct(StringComparer.Ordinal))
            {
                if (_shareIds.TryGetValue(share, out string? id) && await _history.ShareCandles(id, calendar, timeframe, now, _settings.WarmupCandles, cancellationToken) is { Loading: false } read)
                {
                    named[share] = read.Items;
                }
            }

            foreach (Run run in runs)
            {
                Dictionary<string, IReadOnlyList<HistoryCandle>>? own = null;
                foreach (string share in run.Named.Where(named.ContainsKey))
                {
                    own ??= new Dictionary<string, IReadOnlyList<HistoryCandle>>(StringComparer.Ordinal);
                    own[share] = named[share];
                }

                _warmed.Enqueue(new Warmup(run, symbol, Loading: false, candles.Items, [], own) { Missing = candles.Missing });
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            foreach (Run run in runs)
            {
                _warmed.Enqueue(Refused(run, symbol, exception));
            }
        }
        finally
        {
            _parallel.Release();
        }
    }

    // Whether the pair is to be read for the run now: it has no state yet, or it waits and its retry is due.
    private static bool ToRead(Run run, string symbol, DateTimeOffset now)
    {
        return !run.Pairs.TryGetValue(symbol, out PairState? state) || (state.State == WarmState.Waiting && state.RetryAt <= now);
    }

    private async Task ReadWarmupAsync(IReadOnlyList<Run> runs, TimeSpan timeframe, string symbol, string instrument, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await _parallel.WaitAsync(cancellationToken);
        try
        {
            RecentRead<HistoryCandle> candles = await _history.Candles(instrument, timeframe, now, _settings.WarmupCandles, cancellationToken);
            if (candles.Loading)
            {
                foreach (Run run in runs)
                {
                    _warmed.Enqueue(new Warmup(run, symbol, Loading: true, [], [], null));
                }

                return;
            }

            DateTimeOffset from = candles.Items.Count > 0 ? candles.Items[0].OpenTime - TimeSpan.FromDays(1) : now - TimeSpan.FromDays(2);
            RecentRead<HistoryPayment> funding = await _history.Funding(instrument, from, now, cancellationToken);
            // The points of open interest only for a timeframe with a graph with the node «OI», one read for the pair and the
            // timeframe: the last point of each interval of the candles (change add-idea-score, design.md, decision 6). A read
            // that fails holds back only the graphs with the node; the others of the timeframe warm up (task 8.6).
            RecentRead<OpenInterestPoint>? interest = null;
            Exception? interestFailure = null;
            if (runs.Any(run => run.OpenInterest))
            {
                try
                {
                    interest = await _history.OpenInterestPoints(instrument, timeframe, now, _settings.WarmupCandles, cancellationToken);
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    interestFailure = exception;
                }
            }

            var named = new Dictionary<string, IReadOnlyList<HistoryCandle>>(StringComparer.Ordinal);
            foreach (string pair in runs.SelectMany(run => run.Named).Distinct(StringComparer.Ordinal))
            {
                if (_pairs.TryGetValue(pair, out string? id) && await _history.Candles(id, timeframe, now, _settings.WarmupCandles, cancellationToken) is { Loading: false } read)
                {
                    named[pair] = read.Items;
                }
            }

            foreach (Run run in runs)
            {
                if (run.OpenInterest && interestFailure is { } refused)
                {
                    _warmed.Enqueue(Refused(run, symbol, refused));
                    continue;
                }

                Dictionary<string, IReadOnlyList<HistoryCandle>>? own = null;
                foreach (string pair in run.Named.Where(named.ContainsKey))
                {
                    own ??= new Dictionary<string, IReadOnlyList<HistoryCandle>>(StringComparer.Ordinal);
                    own[pair] = named[pair];
                }

                _warmed.Enqueue(new Warmup(run, symbol, funding.Loading || (run.OpenInterest && interest?.Loading == true), candles.Items, funding.Items, own)
                {
                    OpenInterest = run.OpenInterest ? interest?.Items : null
                });
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The service did not answer, refused or timed out — the timeout of the REST is a cancellation too, but not by the
            // stop of the scanner (task 19.2): the pair is read again later, and the reason is told.
            foreach (Run run in runs)
            {
                _warmed.Enqueue(Refused(run, symbol, exception));
            }
        }
        finally
        {
            _parallel.Release();
        }
    }

    // A read of the warm-up that failed: the pair of the run is read again later, and the reason is told.
    private static Warmup Refused(Run run, string symbol, Exception exception)
    {
        return new Warmup(run, symbol, Loading: true, [], [], null)
        {
            Failure = exception.Message,
            Reason = exception is HistoryUnavailableException refusal ? refusal.Reason : exception.GetType().Name
        };
    }

    // The graphs of the warmed pairs go through the history read; what they ordered there is no idea.
    private void ApplyWarmups(DateTimeOffset now)
    {
        List<Warmup> ready = [.. _joining];
        _joining.Clear();
        while (_warmed.TryDequeue(out Warmup? read))
        {
            ready.Add(read);
        }

        foreach (Warmup taken in ready)
        {
            Warmup warmup = taken;
            if (!warmup.Run.Pairs.TryGetValue(warmup.Symbol, out PairState? state) || state.State != WarmState.Reading)
            {
                continue;
            }

            if (!warmup.Loading && warmup.Run.Exchange == MarketExchange.Bybit)
            {
                Join join = JoinOf(warmup, out DateTimeOffset at);
                if (join == Join.Waiting)
                {
                    // The book still catches up the candles after those of the REST: the pair waits for it, without a new read.
                    _joining.Add(warmup);
                    continue;
                }

                if (join == Join.Missed)
                {
                    // The book closed the boundary without the candle at the join — the REST lags behind the start of the book,
                    // or a hole came after the read (task 20.4): it will not come, so the pair is read from the REST again.
                    warmup = warmup with
                    {
                        Loading = true,
                        Failure = $"The book does not hold the candle of {at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} at the join of the warm-up after the REST",
                        Reason = "The book does not hold the candle at the join of the warm-up"
                    };
                }
            }

            state.Failure = warmup.Failure;
            if (warmup.Failure is { } failure)
            {
                Failed(warmup.Symbol, warmup.Reason ?? failure, failure, now);
            }

            if (warmup.Loading)
            {
                state.State = WarmState.Waiting;
                state.RetryAt = now + _settings.WarmupRetry;
                continue;
            }

            // A warm-up starts the pair from nothing: a pair that left the catalog and came back has no state of before.
            Forget(warmup.Run, warmup.Symbol);
            state = new PairState { State = WarmState.Reading };
            warmup.Run.Pairs[warmup.Symbol] = state;
            try
            {
                foreach ((ClosedCandle candle, CandleFacts facts, IReadOnlyDictionary<string, ClosedCandle>? pairs) in PairCandles.WithPairs(
                             warmup.Run.Timeframe,
                             warmup.Candles,
                             warmup.Funding,
                             warmup.Named,
                             warmup.OpenInterest))
                {
                    Step(warmup.Run, warmup.Symbol, candle, facts, pairs);
                    state.WarmedUntil = candle.CloseTime;
                }

                if (warmup.Run.Exchange == MarketExchange.TInvest)
                {
                    // The windows of the main session history reached (change add-moex-ideas, decision 10): the depth less
                    // those missing at the start of a shorter history. A quiet window without trades has no candle and is
                    // no shortage: a share that trades rarely gives fewer candles than windows.
                    state.Received = Math.Max(0, _settings.WarmupCandles - warmup.Missing);
                    FillShareFromBook(warmup.Run, warmup.Symbol, state);
                }
                else
                {
                    FillFromBook(warmup.Run, warmup.Symbol, state);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                PairFailed(warmup.Run, warmup.Symbol, exception, now);
                continue;
            }

            state.State = WarmState.Warm;
        }
    }

    // A failed warm-up goes to the journal no more than once a minute for one reason — the code and what was asked, not the
    // body of the answer (task 19.4): 831 pairs refused alike give one line whatever their bodies. The reasons told are kept
    // for a minute and no more than a bounded number of them.
    private void Failed(string symbol, string reason, string failure, DateTimeOffset now)
    {
        _lastFailure = failure;
        if (!ToldWithinTheMinute(_logged, reason, now))
        {
            _logger?.LogWarning("The warm-up of {Symbol} failed and is read again in {Retry}: {Failure}", symbol, _settings.WarmupRetry, failure);
        }
    }

    // Whether the journal was told this reason within the last minute; when not, it is remembered as told now in the
    // memory given, which keeps no more than LoggedReasons of them.
    private static bool ToldWithinTheMinute(Dictionary<string, DateTimeOffset> memory, string reason, DateTimeOffset now)
    {
        if (memory.TryGetValue(reason, out DateTimeOffset logged) && now - logged < OneMinute)
        {
            return true;
        }

        if (memory.Count >= LoggedReasons)
        {
            foreach (string told in memory.Where(item => now - item.Value >= OneMinute).Select(item => item.Key).ToList())
            {
                memory.Remove(told);
            }

            if (memory.Count >= LoggedReasons)
            {
                memory.Clear();
            }
        }

        memory[reason] = now;
        return false;
    }

    // Starts the reads of the close of the session before of the shares that have it to settle (third round of
    // add-moex-shares, finding N5). The session is the last one that ended by now. A share the book holds a minute of that
    // session for needs none. While the feed may still bring those minutes — the session ended within the 24 hours it
    // catches up, and it is not live yet — the share waits; otherwise the day candle of that session is read, under the
    // limit of the warm-ups. A calendar that does not answer puts every share off for the retry of a warm-up.
    // Fourth round, finding N5: the pass never waits for the calendar. It is asked in the background, as the closes are
    // read, and its answer comes through a queue; until one came, the shares wait and the pairs go on.
    private void ReadCloses(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_calendars is null || !AnyCloseDue(now))
        {
            return;
        }

        TakeCalendars(now);
        if (!AnyCloseDue(now))
        {
            // A failure that came put the shares off.
            return;
        }

        if ((_calendar is null || now - _calendarAt >= OneMinute) && _calendarReading is not { IsCompleted: false })
        {
            AskCalendar(cancellationToken);
            TakeCalendars(now);
        }

        if (_calendar is not { } calendar)
        {
            // No calendar has come yet: the shares wait for it, and nothing else does.
            return;
        }

        if (calendar.LastSessionBy(now) is not { } session)
        {
            // The calendar knows no session before now: asked again later, when it may.
            PutOff(now);
            return;
        }

        if (session.ClosingAuctionEnd > _started - CatchUp && LiveSince is null)
        {
            // The feed is still catching up the 24 hours the session ended in: what it brings is looked at once it is live.
            return;
        }

        foreach ((string symbol, ShareClose close) in _closes)
        {
            if (close.State != CloseState.Waiting || close.RetryAt > now)
            {
                continue;
            }

            if (Book.HoldsMinute(symbol, session.Start, session.ClosingAuctionEnd))
            {
                close.State = CloseState.Settled;
                continue;
            }

            close.State = CloseState.Reading;
            Task read = ReadCloseAsync(symbol, close.Instrument, calendar, session, cancellationToken);
            lock (_fetching)
            {
                _fetching.Add(read);
            }
        }
    }

    // The calendar of the shares while a strategy is enabled on them or an idea of a share is open (change add-moex-ideas,
    // design.md, decision 2): asked in the background at most once a minute, as for the closes. Once it first came, the open
    // ideas of shares are looked at for the time the bench did not keep the live data, and the holes told before it.
    private void KeepCalendar(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_calendars is null || (!SharesOn && !_open.Any(idea => idea.Exchange == MarketExchange.TInvest)))
        {
            return;
        }

        TakeCalendars(now);
        if ((_calendar is null || now - _calendarAt >= OneMinute) && _calendarReading is not { IsCompleted: false })
        {
            AskCalendar(cancellationToken);
            TakeCalendars(now);
        }

        if (_calendar is not { } calendar)
        {
            return;
        }

        if (!_shareHolesChecked)
        {
            // The feed catches up the day before the start: an idea of a share counted up to earlier lost the minutes of
            // the main session between, if there were any (spec strategy-ideas «Простой и выходные у идей акций»).
            _shareHolesChecked = true;
            ExcludeByHole(calendar, DateTimeOffset.MinValue, _started - CatchUp + CatchUpMargin);
        }

        foreach (FeedGap gap in _shareGaps)
        {
            ExcludeByHole(calendar, gap.From, gap.Until);
        }

        _shareGaps.Clear();
    }

    // Excludes the open ideas of shares counted up to a moment before the end of a hole [from, until) of the minutes of
    // shares, when the main session traded in the part of the hole after that moment.
    private void ExcludeByHole(TradingCalendar calendar, DateTimeOffset from, DateTimeOffset until)
    {
        foreach (Idea idea in _open.Where(idea => idea.State == IdeaState.Open && idea.Exchange == MarketExchange.TInvest && idea.ExitTime is null))
        {
            DateTimeOffset progress = idea.ComputedUntil is { } computed ? computed + OneMinute : idea.Moment;
            DateTimeOffset start = progress > from ? progress : from;
            if (start < until && (idea.Until is not { } end || start < end) && calendar.Elapsed(start, until) > TimeSpan.Zero)
            {
                IdeaCycle.Exclude(idea, IdeaCycle.NoData);
                _dirty.Add(idea);
            }
        }
    }

    private bool AnyCloseDue(DateTimeOffset now)
    {
        return _closes.Values.Any(close => close.State == CloseState.Waiting && close.RetryAt <= now);
    }

    // The answers of the calendar that came: the newest calendar is taken; a failure while none came puts the shares off.
    private void TakeCalendars(DateTimeOffset now)
    {
        while (_calendarsRead.TryDequeue(out CalendarRead? read))
        {
            if (read.Calendar is { } arrived)
            {
                _calendar = arrived;
                _calendarAt = now;
            }
            else if (_calendar is null)
            {
                PutOff(now);
                if (!ToldWithinTheMinute(_shareLogged, "the calendar of the shares", now))
                {
                    _logger?.LogWarning(read.Failure, "The trading calendar of the shares was not read; the closes of the session before of the shares are read in {Retry}.", _settings.WarmupRetry);
                }
            }
        }
    }

    // Asks the calendar of the shares without waiting for it (fourth round, finding N5): an answer at hand — the provider
    // keeps the calendar it read — is queued at once, one still to come is queued when it comes. A provider that never
    // answers keeps one read under way and no more.
    private void AskCalendar(CancellationToken cancellationToken)
    {
        ValueTask<TradingCalendar> asked;
        try
        {
            asked = _calendars!.Get(Domain.ValueObjects.MarketData.Enums.Exchange.TInvest, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _calendarsRead.Enqueue(new CalendarRead(null, exception));
            return;
        }

        if (!asked.IsCompleted)
        {
            _calendarReading = AwaitCalendarAsync(asked.AsTask(), cancellationToken);
            return;
        }

        try
        {
            _calendarsRead.Enqueue(new CalendarRead(asked.Result, null));
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _calendarsRead.Enqueue(new CalendarRead(null, exception));
        }
    }

    private async Task AwaitCalendarAsync(Task<TradingCalendar> asked, CancellationToken cancellationToken)
    {
        try
        {
            _calendarsRead.Enqueue(new CalendarRead(await asked, null));
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _calendarsRead.Enqueue(new CalendarRead(null, exception));
        }
        catch (OperationCanceledException)
        {
            // The scanner stops.
        }
    }

    /// <summary>
    ///     The pause before the close of a share is asked again after its <paramref name="attempt" />-th read that is still
    ///     loading or failed (fourth round, finding N7): <see cref="ScannerSettings.WarmupRetry" />, doubled after every
    ///     such read, no longer than <see cref="ScannerSettings.ShareCloseRetryLimit" />.
    /// </summary>
    internal static TimeSpan ClosePause(ScannerSettings settings, int attempt)
    {
        TimeSpan ceiling = settings.ShareCloseRetryLimit > TimeSpan.Zero ? settings.ShareCloseRetryLimit : settings.WarmupRetry;
        TimeSpan pause = settings.WarmupRetry;
        for (int doubled = 1; doubled < attempt && pause < ceiling; doubled++)
        {
            pause += pause;
        }

        return pause < ceiling ? pause : ceiling;
    }

    private void PutOff(DateTimeOffset now)
    {
        foreach (ShareClose close in _closes.Values.Where(close => close.State == CloseState.Waiting && close.RetryAt <= now))
        {
            close.RetryAt = now + _settings.WarmupRetry;
        }
    }

    // One bounded read for a share: its day candle of the session, assembled from the candles of the service of that day.
    private async Task ReadCloseAsync(string symbol, string instrument, TradingCalendar calendar, MainSession session, CancellationToken cancellationToken)
    {
        await _parallel.WaitAsync(cancellationToken);
        try
        {
            RecentRead<HistoryCandle> read = await _history.ShareCandles(instrument, calendar, TimeSpan.FromDays(1), session.ClosingAuctionEnd, 1, cancellationToken);
            HistoryCandle? day = read.Items.LastOrDefault(candle => candle.OpenTime >= session.Start && candle.OpenTime < session.ClosingAuctionEnd);
            _closesRead.Enqueue(new CloseRead(symbol, instrument, session, read.Loading, day?.ToClosedCandle(TimeSpan.FromDays(1)).Close, null));
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The service did not answer, refused or timed out: asked again later, as a warm-up is.
            _closesRead.Enqueue(new CloseRead(symbol, instrument, session, Loading: true, null, exception));
        }
        finally
        {
            _parallel.Release();
        }
    }

    // The closes read go into the book here, by the one reader of the book: as a minute without trades at the last minute of
    // the session. A share without a trade that day, or one the service does not cover it for, has none and is not asked
    // again.
    private void ApplyCloses(DateTimeOffset now)
    {
        while (_closesRead.TryDequeue(out CloseRead? read))
        {
            if (!_closes.TryGetValue(read.Symbol, out ShareClose? close) || close.Instrument != read.Instrument || close.State != CloseState.Reading)
            {
                continue;
            }

            if (read.Loading)
            {
                // Fourth round, finding N7: every read still loading or failed doubles the pause, up to its ceiling, and a share
                // that failed ShareCloseFailures times is given up until the set of shares changes, with one warning.
                close.Attempts++;
                if (read.Failure is { } failure)
                {
                    close.Failures++;
                    if (close.Failures >= Math.Max(1, _settings.ShareCloseFailures))
                    {
                        close.State = CloseState.GivenUp;
                        _logger?.LogWarning(
                            "The close of the session before of {Symbol} failed {Failures} times and is not read any more until the set of shares changes: {Failure}",
                            read.Symbol,
                            close.Failures,
                            failure.Message);
                        continue;
                    }
                }

                TimeSpan pause = ClosePause(_settings, close.Attempts);
                close.State = CloseState.Waiting;
                close.RetryAt = now + pause;
                if (read.Failure is { } refused && !ToldWithinTheMinute(_shareLogged, $"the close of a share: {(refused as HistoryUnavailableException)?.Reason ?? refused.GetType().Name}", now))
                {
                    _logger?.LogWarning("The close of the session before of {Symbol} was not read and is read again in {Retry}: {Failure}", read.Symbol, pause, refused.Message);
                }

                continue;
            }

            if (read.Close is { } price)
            {
                Book.Seed(read.Symbol, read.Session.ClosingAuctionEnd - OneMinute, price);
            }

            close.State = CloseState.Settled;
        }
    }

    // Whether the book holds the candles between the last one of the REST and the boundary the pair is filled up to: only a
    // candle the book closed and has every minute of is taken from it (task 19.3). The pair waits while the book has not
    // closed the boundary yet, or while the catch-up has not told the minutes of the pair up to it (task 20.5); once the book
    // closed it, a candle at the join it does not hold is missed for good (task 20.4).
    // <paramref name="at" /> is the open of the candle at the join.
    private Join JoinOf(Warmup warmup, out DateTimeOffset at)
    {
        at = DateTimeOffset.MinValue;
        if (warmup.Candles.Count == 0)
        {
            return Join.Joined;
        }

        TimeSpan timeframe = warmup.Run.Timeframe;
        DateTimeOffset until = FilledUntil(timeframe);
        at = warmup.Candles[^1].OpenTime + timeframe;
        if (at >= until)
        {
            return Join.Joined;
        }

        if (!Book.Closed(until))
        {
            return Join.Waiting;
        }

        if (!Book.Holds(timeframe, at))
        {
            return Join.Missed;
        }

        // The book closed the boundary for every pair, but a catch-up told one pair at a time may not have told this one yet
        // (task 20.5): until the feed is live the pair waits for its own minute of the boundary; once it is live, a pair
        // without that minute had no trades then, and a quiet pair does not wait for ever.
        return _live || (Book.LastMinuteOf(warmup.Symbol) is { } last && last + OneMinute >= until) ? Join.Joined : Join.Waiting;
    }

    // The last boundary of the timeframe of an idea its exchange computed.
    private DateTimeOffset FilledUntil(Idea idea)
    {
        return idea.Exchange == MarketExchange.TInvest
            ? _shareBoundaries.TryGetValue(idea.Timeframe, out DateTimeOffset seen) ? seen : _started
            : FilledUntil(idea.Timeframe);
    }

    private DateTimeOffset FilledUntil(TimeSpan timeframe)
    {
        return _boundaries.TryGetValue(timeframe, out DateTimeOffset seen) ? seen : Floor(_started, timeframe);
    }

    // The candles between the last one the REST gave and the last boundary the scanner computed come from the book (task
    // 18.15): the REST may not have the candle of that boundary yet, and the graph would see a hole. They are of the warm-up:
    // what the graph orders on them is no idea.
    private void FillFromBook(Run run, string symbol, PairState state)
    {
        DateTimeOffset until = FilledUntil(run.Timeframe);
        DateTimeOffset from = state.WarmedUntil == DateTimeOffset.MinValue ? until : state.WarmedUntil;
        for (DateTimeOffset close = from + run.Timeframe; close <= until; close += run.Timeframe)
        {
            if (Book.Candle(symbol, run.Timeframe, close - run.Timeframe) is not { } candle)
            {
                continue;
            }

            Dictionary<string, ClosedCandle>? pairs = null;
            foreach (string named in run.Named)
            {
                if (Book.Candle(named, run.Timeframe, close - run.Timeframe) is { } other)
                {
                    pairs ??= new Dictionary<string, ClosedCandle>(StringComparer.Ordinal);
                    pairs[named] = other;
                }
            }

            Step(run, symbol, candle, Facts(run, symbol, close), pairs ?? (run.Named.Count > 0 ? new Dictionary<string, ClosedCandle>() : null));
            state.WarmedUntil = close;
        }
    }

    // The candles of the windows of a share between the last one of history and the last boundary of the shares computed
    // come from the book, as those of a pair do; a window the book holds no trade of has no candle.
    private void FillShareFromBook(Run run, string symbol, PairState state)
    {
        if (_calendar is not { } calendar || !_shareBoundaries.TryGetValue(run.Timeframe, out DateTimeOffset until))
        {
            return;
        }

        DateTimeOffset from = state.WarmedUntil == DateTimeOffset.MinValue ? until : state.WarmedUntil;
        foreach (TimeRange window in calendar.Windows(from, until, run.Timeframe))
        {
            if (Book.Candle(symbol, window) is not { } candle)
            {
                continue;
            }

            Step(run, symbol, candle, new CandleFacts(null, null), NamedOf(run, window));
            state.WarmedUntil = window.Until;
        }
    }

    // The candles of the shares the graph names in a window, as a graph of a share reads them.
    private Dictionary<string, ClosedCandle>? NamedOf(Run run, TimeRange window)
    {
        Dictionary<string, ClosedCandle>? named = null;
        foreach (string share in run.Named)
        {
            if (Book.Candle(share, window) is { } other)
            {
                named ??= new Dictionary<string, ClosedCandle>(StringComparer.Ordinal);
                named[share] = other;
            }
        }

        return named ?? (run.Named.Count > 0 ? new Dictionary<string, ClosedCandle>() : null);
    }

    // The graph of a pair failed: the pair goes back to waiting, with a line in the journal, and is warmed up again later;
    // the other pairs go on (task 18.8).
    private void PairFailed(Run run, string symbol, Exception exception, DateTimeOffset now)
    {
        _logger?.LogWarning(exception, "The graph of {Run} on {Symbol} failed; the pair is warmed up again in {Retry}.", run.Key, symbol, _settings.WarmupRetry);
        Forget(run, symbol);
        run.Pairs[symbol] = new PairState { State = WarmState.Waiting, RetryAt = now + _settings.WarmupRetry };
    }

    private static void Forget(Run run, string symbol)
    {
        run.Pairs.Remove(symbol);
        run.Values.Remove(symbol);
        run.Executor?.Forget(symbol);
        run.Signals?.Forget(symbol);
    }

    private async Task Guarded(string what, Func<CancellationToken, Task> write, CancellationToken cancellationToken)
    {
        try
        {
            await write(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger?.LogError(exception, "The scanner could not write {What}; it tries again on the next pass.", what);
        }
    }

    // What the graph of a live candle knows at its close besides the candle: the last payment and, for a graph with the node
    // «OI», the last point of open interest before the close (change add-idea-score, design.md, decision 6).
    private CandleFacts Facts(Run run, string symbol, DateTimeOffset close)
    {
        return new CandleFacts(Book.LastPayment(symbol, close), run.OpenInterest ? Book.LastOpenInterest(symbol, close) : null);
    }

    // A strategy is stepped for its order; a label keeps the value of its signal at the close.
    private static StrategyStep? Step(Run run, string symbol, ClosedCandle candle, CandleFacts facts, IReadOnlyDictionary<string, ClosedCandle>? pairs)
    {
        if (run.Executor is { } executor)
        {
            return executor.Step(symbol, candle, facts, pairs);
        }

        run.Values[symbol] = (candle.CloseTime, run.Signals!.Value(symbol, candle, facts, pairs));
        return null;
    }

    // Every candle closed since the last pass, in the order of the closes; at one close the labels go before the strategies,
    // and the ideas of a strategy on a candle get the labels and the burst of that close. The ideas wait in the pending ones
    // until they are written: a failed write keeps them for the next pass (task 18.8).
    private void Boundaries(DateTimeOffset now)
    {
        // The former run of a label may be on another timeframe while the new one warms up (task 18.14).
        TimeSpan[] timeframes =
        [
            .. _slots.Values.Where(slot => slot.Current.Exchange == MarketExchange.Bybit)
                .SelectMany(slot => slot.Previous is { } previous ? [slot.Current.Timeframe, previous.Timeframe] : new[] { slot.Current.Timeframe }).Distinct()
        ];
        SortedDictionary<DateTimeOffset, List<TimeSpan>> closes = [];
        foreach (TimeSpan timeframe in timeframes)
        {
            DateTimeOffset last = _boundaries.TryGetValue(timeframe, out DateTimeOffset seen) ? seen : Floor(_started, timeframe);
            for (DateTimeOffset close = last + timeframe; BoundaryClosed(close); close += timeframe)
            {
                if (!closes.TryGetValue(close, out List<TimeSpan>? at))
                {
                    at = [];
                    closes[close] = at;
                }

                at.Add(timeframe);
                last = close;
            }

            _boundaries[timeframe] = last;
        }

        // A payment at a close belongs to the next candle (task 27.3), as in a backtest: the live close of a candle waits
        // for no payment, and every pair is computed at once.
        foreach ((DateTimeOffset close, List<TimeSpan> at) in closes)
        {
            WalkPending(close);
            Release(close);
            List<Idea> born = Compute(close, at, [.. _pairs.Keys], now, MarketExchange.Bybit);
            Burst(born, born);
            _pending.AddRange(born);
        }

        ShareBoundaries(now);
    }

    // The candles of the shares that closed since the last pass (change add-moex-ideas, design.md, decision 2): the ends of
    // the windows of the calendar, each closed by the rule of the shares; computed in the order of the closes as those of
    // the pairs. The first boundary of a timeframe is the last end of a window by the start: candles that closed before it
    // give no ideas.
    private void ShareBoundaries(DateTimeOffset now)
    {
        if (_calendar is not { } calendar)
        {
            return;
        }

        TimeSpan[] timeframes =
        [
            .. _slots.Values.Where(slot => slot.Current.Exchange == MarketExchange.TInvest)
                .SelectMany(slot => slot.Previous is { } previous ? [slot.Current.Timeframe, previous.Timeframe] : new[] { slot.Current.Timeframe }).Distinct()
        ];
        SortedDictionary<DateTimeOffset, List<TimeSpan>> closes = [];
        foreach (TimeSpan timeframe in timeframes)
        {
            if (!_shareBoundaries.TryGetValue(timeframe, out DateTimeOffset last))
            {
                last = LastWindowEnd(calendar, _started, timeframe) ?? _started;
            }

            foreach (TimeRange window in calendar.Windows(last, now, timeframe))
            {
                if (window.Until <= last)
                {
                    continue;
                }

                if (!ShareBoundaryClosed(window.Until, now))
                {
                    break;
                }

                if (!closes.TryGetValue(window.Until, out List<TimeSpan>? at))
                {
                    at = [];
                    closes[window.Until] = at;
                }

                at.Add(timeframe);
                last = window.Until;
            }

            _shareBoundaries[timeframe] = last;
        }

        foreach ((DateTimeOffset close, List<TimeSpan> at) in closes)
        {
            WalkPending(close);
            Release(close);
            List<Idea> born = Compute(close, at, [.. _shareIds.Keys], now, MarketExchange.TInvest);
            Burst(born, born);
            _pending.AddRange(born);
        }
    }

    // The end of the last window of the timeframe closed by the moment, looked for in the ten days before it; null when the
    // calendar has none there.
    private static DateTimeOffset? LastWindowEnd(TradingCalendar calendar, DateTimeOffset moment, TimeSpan timeframe)
    {
        for (DateOnly day = TradingCalendar.DayOf(moment); day >= TradingCalendar.DayOf(moment).AddDays(-10); day = day.AddDays(-1))
        {
            DateTimeOffset? end = null;
            foreach (TimeRange window in calendar.Windows(day, timeframe).Where(window => window.Until <= moment))
            {
                end = window.Until;
            }

            if (end is not null)
            {
                return end;
            }
        }

        return null;
    }

    // Whether the candles of the shares with the close <paramref name="close" /> are closed (spec market-live-feed «Момент
    // закрытия свечи акции»): the delay after the close passed and the feed of shares told a minute that ends at the close or
    // later — while it catches up, one that opens at the close or later —, or the live feed of shares told nothing for the
    // wait after the close. A minute of a pair closes no candle of a share.
    private bool ShareBoundaryClosed(DateTimeOffset close, DateTimeOffset now)
    {
        if (now < close + _settings.CloseDelay)
        {
            return false;
        }

        if (_lastShareMinute is { } last && last + OneMinute >= close && (_shareLive || last >= close))
        {
            return true;
        }

        return _shareLive && now >= close + _settings.ShareCloseWait;
    }

    // The labels, then the strategies, on the candles of the pairs that close at <paramref name="close" />. Gives the ideas.
    private List<Idea> Compute(DateTimeOffset close, List<TimeSpan> at, IReadOnlyCollection<string> symbols, DateTimeOffset now, MarketExchange exchange)
    {
        foreach (Slot slot in _slots.Values.Where(slot => slot.Current.Exchange == exchange && slot.Current.Label is not null && Closes(slot, at)))
        {
            StepAll(slot, close, at, now, symbols);
        }

        List<Idea> born = [];
        foreach (Slot slot in _slots.Values.Where(slot => slot.Current.Exchange == exchange && slot.Current.Strategy is not null && Closes(slot, at)))
        {
            born.AddRange(StepAll(slot, close, at, now, symbols));
        }

        return born;
    }

    // «⚡ всплеск» on the ideas of <paramref name="labelled" /> whose side and timeframe have at least the threshold of pairs
    // among the ideas of the candle, <paramref name="candle" />.
    private void Burst(IReadOnlyCollection<Idea> candle, IReadOnlyCollection<Idea> labelled)
    {
        // The ideas of the pairs and of the shares count apart, each by the thresholds of its exchange (change add-moex-ideas).
        foreach (IGrouping<(TimeSpan, EntrySide, MarketExchange), Idea> group in candle.GroupBy(idea => (idea.Timeframe, idea.Side, idea.Exchange)))
        {
            if (group.Select(idea => idea.Symbol).Distinct().Count() >= _burst.BurstOf(group.Key.Item1, group.Key.Item3))
            {
                foreach (Idea idea in group.Where(idea => labelled.Contains(idea) && !idea.Labels.Contains(IdeasSettings.BurstLabel)))
                {
                    idea.Labels = [.. idea.Labels, IdeasSettings.BurstLabel];
                }
            }
        }
    }

    // The held orders whose minute of the close is known now (task 27.1), before <paramref name="before" /> when given: the
    // rule of a backtest of a strategy by plan (PairPosition.Enter) takes the order of the close C when the previous cycle
    // exited at C or earlier, and a stop or a target in the minute [C, C+1) exits at C. The holding idea is walked through
    // that minute here: it exited in it — the idea of C is born, with the moment and the price of that close and the labels
    // of it; it did not, or the pair had no trades then while the feed is past it, or it was left out meanwhile — there is
    // no idea, as the backtest skips the order. A held order still unknown at a later close of its timeframe is dropped: the
    // minute before that close came for every pair. The ideas born late get «⚡ всплеск» by the ideas of their close the
    // scanner still holds.
    private void Release(DateTimeOffset? before = null)
    {
        if (_held.Count == 0)
        {
            return;
        }

        DateTimeOffset last = Book.LastMinute ?? DateTimeOffset.MinValue;
        List<Idea> born = [];
        foreach (Held held in _held.ToList())
        {
            Idea holding = held.Holding;
            if (holding.Exchange == MarketExchange.Bybit && Book.LastMinute is null)
            {
                // The feed of pairs told nothing yet: no minute of a pair is known.
                continue;
            }

            if (holding.State == IdeaState.Open && holding.ExitTime is null && !(holding.ComputedUntil >= held.Close))
            {
                DateTimeOffset from = holding.ComputedUntil is { } until ? until + OneMinute : holding.Moment;
                DateTimeOffset to = held.Close + OneMinute < End(holding) ? held.Close + OneMinute : End(holding);
                foreach (LiveMinute minute in Book.Minutes(holding.Symbol, from, to))
                {
                    if (IdeaCycle.Minute(holding, Candle(minute), CostsOf(holding), CalendarOf(holding)))
                    {
                        break;
                    }
                }

                if (_open.Contains(holding))
                {
                    _dirty.Add(holding);
                }
            }

            bool? taken = holding switch
            {
                { State: IdeaState.Excluded } => false,
                { ExitTime: { } exit } => exit <= held.Close,
                { ComputedUntil: { } until } when until >= held.Close => false,
                _ when ReachedOf(holding, held.Close + OneMinute, last) => false,
                _ when before is { } next && next >= held.Close + held.Idea.Timeframe => false,
                _ => null
            };
            if (taken is null)
            {
                continue;
            }

            _held.Remove(held);
            if (taken == true)
            {
                born.Add(held.Idea);
            }
        }

        if (born.Count == 0)
        {
            return;
        }

        foreach (IGrouping<DateTimeOffset, Idea> close in born.GroupBy(idea => idea.Moment))
        {
            Burst([.. _open.Concat(_ended).Concat(_pending).Where(idea => idea.Moment == close.Key), .. close], [.. close]);
        }

        _pending.AddRange(born);
        if (before is { } at)
        {
            WalkPending(at);
        }
    }

    // An idea born at an earlier close of this pass waits for its write and was not walked yet (task 26.1): before the next
    // close it goes through the minutes of its pair before that close, so a stop or a target it reached ends it for the rule
    // of one open idea there, as the trade of a backtest ends. A pass of the live feed computes one close and has none such.
    private void WalkPending(DateTimeOffset close)
    {
        foreach (Idea idea in _pending.Where(idea => idea.Moment < close && idea.State == IdeaState.Open && idea.ExitTime is null))
        {
            DateTimeOffset from = idea.ComputedUntil is { } until ? until + OneMinute : idea.Moment;
            foreach (LiveMinute minute in Book.Minutes(idea.Symbol, from, close < End(idea) ? close : End(idea)))
            {
                if (IdeaCycle.Minute(idea, Candle(minute), CostsOf(idea), CalendarOf(idea)))
                {
                    break;
                }
            }
        }
    }

    // Whether the candles that close at the moment are closed for every pair. The live feed tells the minute before the close
    // of every pair within the delay of the book. A catch-up is long past the delay already at the first pair of that minute
    // (task 25.1): the service tells it by minute and within a minute by instrument, and a pass in the middle of the batch
    // would compute the other pairs without their last minute for good. Until the feed is live (at the start, after a hole
    // and after a silence) the boundary waits for a minute that opens at the close or later; a catch-up that ends with the
    // minute before the close is computed once the feed is live.
    private bool BoundaryClosed(DateTimeOffset close)
    {
        return Book.Closed(close) && (_live || Book.Past(close));
    }

    // The new ideas in the order they were born; one written goes to the open ones, and a failed write leaves the rest. A
    // fresh idea of the pilot born on the live feed brings its event to the first insert (change add-idea-candidate-shadow,
    // design.md, decision 2): an idea of a catch-up, after a hole or a silence, or older than the limit of the profile brings
    // none.
    private async Task WritePendingAsync(CancellationToken cancellationToken)
    {
        while (_pending.Count > 0)
        {
            Idea idea = _pending[0];
            CandidateIntake? intake = _candidates?.Intake(idea, _live, _time.GetUtcNow());
            if (await _ideas.AddAsync(idea, cancellationToken, intake))
            {
                _open.Add(idea);
            }

            _pending.RemoveAt(0);
        }
    }

    // The runs of a slot on the candle of every pair that closes at <paramref name="close" />: the current run where it is
    // warm, the former version where only it is, on the pairs of <paramref name="symbols" />. Gives the ideas the strategy
    // ordered.
    private List<Idea> StepAll(Slot slot, DateTimeOffset close, List<TimeSpan> at, DateTimeOffset now, IReadOnlyCollection<string> symbols)
    {
        List<Idea> born = [];
        foreach (string symbol in symbols)
        {
            Run? run = RunAt(slot, symbol, close, at);
            TimeSpan timeframe = run?.Timeframe ?? slot.Current.Timeframe;
            bool share = slot.Current.Exchange == MarketExchange.TInvest;
            TimeRange? window = share ? ShareWindow(close, timeframe) : new TimeRange(close - timeframe, close);
            if (run is null || window is not { } span || Book.Candle(symbol, span.Until - span.From, span.From) is not { } candle)
            {
                continue;
            }

            Dictionary<string, ClosedCandle>? pairs = null;
            foreach (string named in run.Named)
            {
                if (Book.Candle(named, span.Until - span.From, span.From) is { } other)
                {
                    pairs ??= new Dictionary<string, ClosedCandle>(StringComparer.Ordinal);
                    pairs[named] = other;
                }
            }

            StrategyStep? step;
            try
            {
                step = Step(run, symbol, candle, share ? new CandleFacts(null, null) : Facts(run, symbol, close), pairs ?? (run.Named.Count > 0 ? new Dictionary<string, ClosedCandle>() : null));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                PairFailed(run, symbol, exception, now);
                continue;
            }

            run.Pairs[symbol].WarmedUntil = close;
            if (step is null || run.Strategy is not { } strategy || step.Entry is null)
            {
                continue;
            }

            // An idea of the strategy on the pair and timeframe stops the order, unless its exit is by this close: an open one,
            // one still waiting for its write, and one the walk already closed past this close while the feed caught up (task
            // 26.1) — the trade of a backtest holds the position up to its exit however far the minutes ran. A stop or a target
            // in the minute of the close exits at the close (task 27.1): while that minute of an open idea is not known, as at a
            // live close, the order is held until it is.
            Idea? holding = _open.Concat(_ended).Concat(_pending).FirstOrDefault(idea => idea.State is (IdeaState.Open or IdeaState.Closed) && idea.StrategyId == strategy.Id
                                                                                      && idea.Symbol == symbol && idea.Timeframe == timeframe && (idea.ExitTime ?? End(idea)) > close);
            if (holding is not null && (holding.State != IdeaState.Open || holding.ExitTime is not null || holding.ComputedUntil >= close))
            {
                continue;
            }

            Idea? idea = share
                ? ShareIdea(step, candle, strategy, timeframe, symbol, close)
                : IdeaBirth.Of(step, candle, strategy.Id, strategy.Name, strategy.Version, timeframe, symbol, LabelsOf(symbol, close, MarketExchange.Bybit));
            if (idea is null)
            {
                continue;
            }

            if (holding is not null)
            {
                _held.Add(new Held(idea, holding, close));
                continue;
            }

            born.Add(idea);
        }

        return born;
    }

    // The idea of a share at a close (change add-moex-ideas, design.md, decisions 3 and 5): born by the rules of a trade of a
    // backtest of shares — none at a candle of the end of trading, no short of a share without the flag — with the end of its
    // time in the trading time, empty while the schedule does not reach it.
    private Idea? ShareIdea(StrategyStep step, ClosedCandle candle, StrategyRunSpec strategy, TimeSpan timeframe, string symbol, DateTimeOffset close)
    {
        if (_calendar is not { } calendar || !_shareSet.TryGetValue(symbol, out Instrument? share))
        {
            return null;
        }

        var venue = new TradeVenue(calendar, share.Share?.ShortEnabled ?? false);
        return IdeaBirth.Of(step, candle, strategy.Id, strategy.Name, strategy.Version, timeframe, symbol, LabelsOf(symbol, close, MarketExchange.TInvest), venue);
    }

    // The window of the calendar of the shares that ends at the close.
    private TimeRange? ShareWindow(DateTimeOffset close, TimeSpan timeframe)
    {
        if (_calendar is not { } calendar)
        {
            return null;
        }

        foreach (TimeRange window in calendar.Windows(TradingCalendar.DayOf(close - OneMinute), timeframe))
        {
            if (window.Until == close)
            {
                return window;
            }
        }

        return null;
    }

    // The run of a slot that computes the pair at the close: the current one where it is ready, else the former one; each on
    // the closes of its own timeframe.
    private static Run? RunAt(Slot slot, string symbol, DateTimeOffset close, List<TimeSpan> at)
    {
        return (at.Contains(slot.Current.Timeframe) ? Ready(slot.Current, symbol, close) : null)
               ?? (slot.Previous is { } previous && at.Contains(previous.Timeframe) ? Ready(previous, symbol, close) : null);
    }

    private static bool Closes(Slot slot, List<TimeSpan> at)
    {
        return at.Contains(slot.Current.Timeframe) || (slot.Previous is { } previous && at.Contains(previous.Timeframe));
    }

    private static bool Warm(Run run, string symbol)
    {
        return run.Pairs.TryGetValue(symbol, out PairState? state) && state.State == WarmState.Warm;
    }

    private static Run? Ready(Run run, string symbol, DateTimeOffset close)
    {
        return run.Pairs.TryGetValue(symbol, out PairState? state) && state.State == WarmState.Warm && close > state.WarmedUntil ? run : null;
    }

    // The texts of the labels whose signal is true on the pair at the last candle of their timeframe closed by the moment; on
    // a share, the labels computed on the shares, by the windows of the calendar (change add-moex-ideas).
    private List<string> LabelsOf(string symbol, DateTimeOffset moment, MarketExchange exchange)
    {
        List<string> texts = [];
        foreach (Slot slot in _slots.Values.Where(slot => slot.Current.Label is not null && slot.Current.Exchange == exchange).OrderBy(slot => slot.Current.Label!.Text, StringComparer.Ordinal))
        {
            // The former label while the new one is not warm on the pair (task 18.14).
            Run run = !Warm(slot.Current, symbol) && slot.Previous is { } previous ? previous : slot.Current;
            DateTimeOffset? last = exchange == MarketExchange.TInvest ? _calendar is { } calendar ? LastWindowEnd(calendar, moment, run.Timeframe) : null : Floor(moment, run.Timeframe);
            if (run.Values.TryGetValue(symbol, out (DateTimeOffset Close, bool? Value) value) && value.Close == last && value.Value == true)
            {
                texts.Add(run.Label!.Text);
            }
        }

        return texts;
    }

    // The open ideas walked through the minutes and payments of the book: the time up once every minute before it came, the
    // outcome once the payment at the exit could come, and the result now with each new minute.
    private void Walk(DateTimeOffset now)
    {
        WalkShares(now);
        if (Book.LastMinute is not { } last)
        {
            return;
        }

        foreach (Idea idea in _open.Where(idea => idea.State == IdeaState.Open && idea.Exchange == MarketExchange.Bybit))
        {
            DateTimeOffset? before = idea.ComputedUntil;
            DateTimeOffset from = idea.ComputedUntil is { } until ? until + OneMinute : idea.Moment;
            foreach (LiveMinute minute in Book.Minutes(idea.Symbol, from, End(idea)))
            {
                if (IdeaCycle.Minute(idea, Candle(minute), _costs))
                {
                    break;
                }
            }

            // The time and a payment wait for the minutes of the pair to reach their moment (task 18.10).
            if (idea.ExitTime is null && Book.Closed(End(idea)) && Reached(idea.Symbol, End(idea), last))
            {
                IdeaCycle.TimeUp(idea);
            }

            DateTimeOffset? funded = idea.FundingUntil;
            foreach (FundingPayment payment in Book.Payments(idea.Symbol).Where(payment => payment.Time <= last + OneMinute && Reached(idea.Symbol, payment.Time, last)))
            {
                if (Book.CloseBefore(idea.Symbol, payment.Time) is { } price)
                {
                    IdeaCycle.Payment(idea, payment.Time, (double)payment.Rate, IdeaCycle.Price(price));
                }
            }

            if (idea.ExitTime is { } exit && idea.State == IdeaState.Open && now >= exit + _settings.ExitWait && last + OneMinute >= exit && !WaitsForPayment(idea, exit, now))
            {
                IdeaCycle.Close(idea, _costs);
            }

            DateTimeOffset at = last + OneMinute;
            if (idea.State == IdeaState.Open && idea.ExitTime is null && idea.NowAt != at && Book.CloseBefore(idea.Symbol, at) is { } close)
            {
                idea.Now = IdeaCycle.Now(idea, IdeaCycle.Price(close), at, _costs);
                idea.NowAt = at;
                _dirty.Add(idea);
            }

            if (idea.ComputedUntil != before || idea.FundingUntil != funded || idea.State != IdeaState.Open || idea.ExitTime is not null)
            {
                _dirty.Add(idea);
            }
        }
    }

    // The open ideas of shares walked through the minutes of the main session in the book (change add-moex-ideas, design.md,
    // decision 4): the end of the time set once the schedule reaches it; the time up once the minutes of the share reached
    // the end, by the rules of a backtest of shares; the outcome with the costs of a share and no payment to wait for; the
    // result now with each new minute of the share, which outside the main session stays as it was.
    private void WalkShares(DateTimeOffset now)
    {
        if (_calendar is not { } calendar)
        {
            return;
        }

        foreach (Idea idea in _open.Where(idea => idea.State == IdeaState.Open && idea.Exchange == MarketExchange.TInvest))
        {
            DateTimeOffset? before = idea.ComputedUntil;
            bool settled = IdeaCycle.Settle(idea, calendar);
            DateTimeOffset from = idea.ComputedUntil is { } until ? until + OneMinute : idea.Moment;
            foreach (LiveMinute minute in Book.Minutes(idea.Symbol, from, End(idea)))
            {
                if (IdeaCycle.Minute(idea, Candle(minute), _shareCosts, calendar))
                {
                    break;
                }
            }

            if (idea.ExitTime is null && idea.Until is { } end && ShareReached(calendar, idea.Symbol, end, now)
                && calendar.SessionOf(TradingCalendar.DayOf(end)) is { } session)
            {
                LiveMinute? after = Book.Minutes(idea.Symbol, end, session.ClosingAuctionEnd).FirstOrDefault();
                IdeaCycle.ShareTimeUp(idea, calendar, after is null ? null : Candle(after), ShareReached(calendar, idea.Symbol, session.ClosingAuctionEnd, now));
            }

            if (idea.ExitTime is { } exit && idea.State == IdeaState.Open && now >= exit + _settings.ExitWait && ShareReached(calendar, idea.Symbol, exit + OneMinute, now))
            {
                IdeaCycle.Close(idea, _shareCosts);
            }

            if (idea.State == IdeaState.Open && idea.ExitTime is null && Book.LastMinuteOf(idea.Symbol) is { } last && last + OneMinute is var at && idea.NowAt != at
                && Book.CloseBefore(idea.Symbol, at) is { } close)
            {
                idea.Now = IdeaCycle.Now(idea, IdeaCycle.Price(close), at, _shareCosts);
                idea.NowAt = at;
                _dirty.Add(idea);
            }

            if (settled || idea.ComputedUntil != before || idea.State != IdeaState.Open || idea.ExitTime is not null)
            {
                _dirty.Add(idea);
            }
        }
    }

    // Whether the minutes of a share reached the moment: its own minute before the moment came, the live feed of shares is
    // far enough past it, or the main session the moment is in — or ends with — is over and the feed of shares is live, so
    // nothing of it is to come.
    private bool ShareReached(TradingCalendar calendar, string symbol, DateTimeOffset moment, DateTimeOffset now)
    {
        if (Book.LastMinuteOf(symbol) is { } own && own + OneMinute >= moment)
        {
            return true;
        }

        if (_shareLive && _lastShareMinute is { } last && last >= moment + PairWait)
        {
            return true;
        }

        DateOnly day = TradingCalendar.DayOf(moment - TimeSpan.FromTicks(1));
        return _shareLive && calendar.SessionOf(day) is { } session && moment <= session.ClosingAuctionEnd && now >= session.ClosingAuctionEnd + _settings.ShareCloseWait;
    }

    // The costs and the calendar the cycle of an idea walks by: those of a share, or of a pair round the clock.
    private TradeCosts CostsOf(Idea idea)
    {
        return idea.Exchange == MarketExchange.TInvest ? _shareCosts : _costs;
    }

    private TradingCalendar? CalendarOf(Idea idea)
    {
        return idea.Exchange == MarketExchange.TInvest ? _calendar : null;
    }

    // Whether the minutes of the instrument of an idea reached the moment, by the clock of its feed.
    private bool ReachedOf(Idea idea, DateTimeOffset moment, DateTimeOffset last)
    {
        return idea.Exchange == MarketExchange.TInvest
            ? _calendar is { } calendar && ShareReached(calendar, idea.Symbol, moment, _time.GetUtcNow())
            : Reached(idea.Symbol, moment, last);
    }

    // Whether an idea whose exit is known waits on for the payment of its pair at the moment of the exit (task 27.2): a
    // backtest counts the payments at entry < t <= exit, and the data service gives a payment a minute or three after its
    // time, later than the usual wait. The time of the payment is the last one before the exit and the interval between the
    // last two, as the next funding of «Рынок» (spec market-overview); a pair with fewer than two payments in the book does
    // not wait. The idea waits until the payment is in the book and counted, or until Scanner:ExitPaymentWait after the
    // exit: then it is closed without it, with a line in the journal.
    private bool WaitsForPayment(Idea idea, DateTimeOffset exit, DateTimeOffset now)
    {
        IReadOnlyList<FundingPayment> payments = Book.Payments(idea.Symbol);
        if (payments.Any(payment => payment.Time == exit))
        {
            return idea.FundingUntil != exit && idea.EntryTime < exit && now < exit + _settings.ExitPaymentWait;
        }

        int last = payments.Count - 1;
        while (last >= 0 && payments[last].Time > exit)
        {
            last--;
        }

        if (last < 1 || payments[last].Time + (payments[last].Time - payments[last - 1].Time) != exit || !(idea.EntryTime < exit))
        {
            return false;
        }

        if (now < exit + _settings.ExitPaymentWait)
        {
            return true;
        }

        _logger?.LogWarning(
            "No payment of {Symbol} for {Payment:O} came within {Wait} of the exit of the idea of {Strategy} of {Moment:O}; the idea is closed without it.",
            idea.Symbol,
            exit,
            _settings.ExitPaymentWait,
            idea.StrategyName,
            idea.Moment);
        return false;
    }

    // Whether the minutes of the pair reached the moment: its minute before the moment came, or the live feed is far enough
    // past the moment that the pair had no trades then (task 19.9: not while the feed catches up).
    private bool Reached(string symbol, DateTimeOffset moment, DateTimeOffset last)
    {
        return (Book.LastMinuteOf(symbol) is { } pair && pair + OneMinute >= moment) || (_live && last >= moment + PairWait);
    }

    private async Task ReadPumpSettingsAsync(CancellationToken cancellationToken)
    {
        if (_pumpSettings is null)
        {
            return;
        }

        PumpSettings settings = await _pumpSettings.GetAsync(cancellationToken);
        if (settings != _pump.Settings)
        {
            _logger?.LogInformation("The settings of the pump changed to {Settings}; they act on the next minutes.", PumpDetector.Describe(settings));
            _pump.Use(settings);
        }
    }

    // The events found since the last write, in one statement; those of a failed write wait for the next pass.
    private async Task WritePumpsAsync(CancellationToken cancellationToken)
    {
        if (_pumpEvents is null || _pumpsFound.Count == 0)
        {
            return;
        }

        await _pumpEvents.AddAsync([.. _pumpsFound], cancellationToken);
        _pumpsFound.Clear();
    }

    private async Task SnapshotAsync(CancellationToken cancellationToken)
    {
        if (Book.LastMinute is not { } last || last == _snapshotMinute || _pairs.Count == 0)
        {
            return;
        }

        // The shares of the set of shares are in the snapshot of the market with their terms (change add-moex-shares).
        MarketPair[] pairs = [.. _pairs.Keys.Concat(Book.Shares).Select(symbol => Book.Snapshot(symbol)).OfType<MarketPair>()];
        await _market.ReplaceAsync(pairs, cancellationToken);
        _snapshotMinute = last;
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        // One statement a pass for every idea that changed (task 18.6).
        await _ideas.SaveAllAsync([.. _dirty], cancellationToken);
        _dirty.Clear();
        // A closed idea whose exit the boundaries of its timeframe have not reached stays for the rule of one open idea (task
        // 26.1); the live feed closes an idea after the boundaries before its exit, so there it stays for no boundary.
        _ended.AddRange(_open.Where(idea => idea.State == IdeaState.Closed && idea.ExitTime > FilledUntil(idea)));
        _ended.RemoveAll(idea => idea.ExitTime <= FilledUntil(idea) || (Book.LastMinute is { } last && idea.ExitTime < last - MarketBook.Kept));
        _open.RemoveAll(idea => idea.State != IdeaState.Open);
    }

    // The end of the time of an idea; one of a share whose end the schedule does not reach yet has none.
    private static DateTimeOffset End(Idea idea)
    {
        return idea.Until ?? DateTimeOffset.MaxValue;
    }

    private static ClosedCandle Candle(LiveMinute minute)
    {
        return new ClosedCandle(minute.OpenTime, minute.OpenTime + OneMinute, minute.Open, minute.High, minute.Low, minute.Close, minute.Volume);
    }

    private static DateTimeOffset Floor(DateTimeOffset moment, TimeSpan step)
    {
        return new DateTimeOffset(moment.UtcTicks - (moment.UtcTicks % step.Ticks), TimeSpan.Zero);
    }

    private enum Join
    {
        Joined,
        Waiting,
        Missed
    }

    private enum CloseState
    {
        Waiting,
        Reading,
        Settled,

        // Failed too often (fourth round, finding N7): not read again until the set of shares changes.
        GivenUp
    }

    // The close of the session before of a share of the set: whether it is still to be read, and when it may be asked.
    private sealed class ShareClose(string instrument)
    {
        public string Instrument { get; } = instrument;

        public CloseState State { get; set; } = CloseState.Waiting;

        public DateTimeOffset RetryAt { get; set; } = DateTimeOffset.MinValue;

        // The reads still loading or failed since the share was last asked from the first pause, and those that failed.
        public int Attempts { get; set; }

        public int Failures { get; set; }
    }

    // A read of the close of a session of a share: still loading or failed, or the close of its day candle, if it has one.
    private sealed record CloseRead(string Symbol, string Instrument, MainSession Session, bool Loading, decimal? Close, Exception? Failure);

    // An answer of the calendar of the shares: the calendar, or why there is none.
    private sealed record CalendarRead(TradingCalendar? Calendar, Exception? Failure);

    private enum WarmState
    {
        Waiting,
        Reading,
        Warm
    }

    private sealed class PairState
    {
        public WarmState State { get; set; } = WarmState.Waiting;

        public DateTimeOffset WarmedUntil { get; set; } = DateTimeOffset.MinValue;

        public DateTimeOffset RetryAt { get; set; } = DateTimeOffset.MinValue;

        // Why the last warm-up read failed; null when it did not.
        public string? Failure { get; set; }

        // How many candles the warm-up of a share got from history (change add-moex-ideas); null for a pair.
        public int? Received { get; set; }
    }

    // A strategy on one timeframe or a label, with its executor and the state of each pair.
    private sealed class Run(string key, TimeSpan timeframe, IReadOnlyList<string> named)
    {
        public string Key { get; } = key;

        public TimeSpan Timeframe { get; } = timeframe;

        public IReadOnlyList<string> Named { get; } = named;

        public StrategyRunSpec? Strategy { get; init; }

        public LabelRunSpec? Label { get; init; }

        public StrategyExecutor? Executor { get; init; }

        public SignalExecutor? Signals { get; init; }

        /// <summary>
        ///     Whether the graph has the node «OI» (change add-idea-score): its warm-up reads the points of open interest.
        /// </summary>
        public bool OpenInterest { get; init; }

        /// <summary>
        ///     The exchange of the instruments the run is computed on (change add-moex-ideas): Bybit, or the shares.
        /// </summary>
        public MarketExchange Exchange { get; init; } = MarketExchange.Bybit;

        public Dictionary<string, PairState> Pairs { get; } = new Dictionary<string, PairState>(StringComparer.Ordinal);

        public Dictionary<string, (DateTimeOffset Close, bool? Value)> Values { get; } = new Dictionary<string, (DateTimeOffset Close, bool? Value)>(StringComparer.Ordinal);
    }

    // The run of a strategy on a timeframe or of a label, and its former version while the current one warms up.
    private sealed class Slot(Run current)
    {
        public Run Current { get; } = current;

        public Run? Previous { get; init; }
    }

    // An order of a close held by an open idea (task 27.1): the idea it gives and the idea that holds it.
    private sealed record Held(Idea Idea, Idea Holding, DateTimeOffset Close);

    private sealed record Warmup(
        Run Run,
        string Symbol,
        bool Loading,
        IReadOnlyList<HistoryCandle> Candles,
        IReadOnlyList<HistoryPayment> Funding,
        IReadOnlyDictionary<string, IReadOnlyList<HistoryCandle>>? Named)
    {
        public string? Failure { get; init; }

        /// <summary>
        ///     The last point of open interest of each interval of the candles, for a graph with the node «OI».
        /// </summary>
        public IReadOnlyList<OpenInterestPoint>? OpenInterest { get; init; }

        // The failure without what changes from one read to the next: the key of the journal (task 19.4).
        public string? Reason { get; init; }

        // How many windows of the warm-up of a share history does not reach at its start (change add-moex-ideas).
        public int Missing { get; init; }
    }
}
