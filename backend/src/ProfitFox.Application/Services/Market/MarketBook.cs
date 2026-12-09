using ProfitFox.Application.Ports.MarketData.Feed;
using ProfitFox.Domain.ValueObjects.Execution;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Services.Market;

/// <summary>
///     The market in the memory of the scanner (change add-ideas-and-market, design.md, decision 3): for each pair its closed
///     minutes of the last day and an hour, the last point of open interest, the last funding rate and the payments of 48
///     hours. The candles of a timeframe, the windows of «Рынок» and the minutes of the outcome of an idea come from here.
///     A minute that comes again replaces the one the book has by pair and open time. A closed minute with a volume of 0 is a
///     minute of the feed without trades (change add-setup-strategies, design.md, decision 12): it moves the clock of the feed
///     — <see cref="LastMinute" />, <see cref="CoveredFrom" />, <see cref="LastMinuteOf" /> — but takes no part in a candle, in
///     the minutes of an idea or in the price of a payment, as a backtest drops such a candle from history. Not thread-safe:
///     one reader applies the feed and asks.
/// </summary>
public sealed class MarketBook(TimeProvider time, TimeSpan closeDelay)
{
    /// <summary>
    ///     How long minutes are kept before the newest one of the pair: a day for the windows, an hour more for the minute
    ///     before the window of 24 hours.
    /// </summary>
    public static readonly TimeSpan Kept = TimeSpan.FromHours(25);

    // How late after the moment a window ago the book of a pair may begin to count the window from its first minute.
    private static readonly TimeSpan BookStartGrace = TimeSpan.FromMinutes(5);

    // How late after the start of a window its first point of open interest may be (change add-pair-window-stats, design.md,
    // decision 3): the points come less often than the minutes.
    private static readonly TimeSpan InterestStartGrace = TimeSpan.FromMinutes(15);

    // The least part of a window the span between its point of open interest at the start and the newest point must cover
    // for the change of the window (change redesign-pair-page, design.md, decision 5): with a point every 5 minutes a short
    // window could else hold a change of a few minutes against the change of the price over all of it.
    private const double InterestCover = 0.5;

    // The least part of the volume of a window whose buy volume must be known for its share of buys (change
    // add-pair-window-stats, design.md, decision 2): the minutes of the catch-up older than 4–8 hours come without it.
    private const decimal BuyShareCover = 0.9m;

    private static readonly TimeSpan PaymentsKept = TimeSpan.FromHours(48);
    private static readonly TimeSpan OneMinute = TimeSpan.FromMinutes(1);
    private readonly Dictionary<string, Pair> _pairs = new Dictionary<string, Pair>(StringComparer.Ordinal);

    // The kind of each pair of the last set of pairs (change add-instrument-kind-filter, decision 3).
    private Dictionary<string, InstrumentKind> _kinds = new Dictionary<string, InstrumentKind>(StringComparer.Ordinal);

    // The shares of the last set of shares by ticker (change add-moex-shares): their minutes are kept as those of a pair, but
    // they move no clock of the feed of pairs, and a hole of their feed is no hole of the pairs.
    private Dictionary<string, Instrument> _shares = new Dictionary<string, Instrument>(StringComparer.Ordinal);

    /// <summary>
    ///     The open time of the newest closed minute the feed told of any pair; null before the first.
    /// </summary>
    public DateTimeOffset? LastMinute { get; private set; }

    /// <summary>
    ///     Since when the book holds every minute the feed told without a hole: the open time of its first minute, or the end
    ///     of the last hole the feed told; null before the first minute. A candle opened earlier may lack minutes (task 19.3).
    /// </summary>
    public DateTimeOffset? CoveredFrom { get; private set; }

    public IReadOnlyList<string> Symbols => [.. _pairs.Keys.Order(StringComparer.Ordinal)];

    /// <summary>
    ///     The open time of the last closed minute of the pair the feed told; null before its first.
    /// </summary>
    public DateTimeOffset? LastMinuteOf(string symbol)
    {
        return _pairs.TryGetValue(symbol, out Pair? pair) ? pair.Last?.OpenTime : null;
    }

    public void Apply(MarketEvent item)
    {
        switch (item)
        {
            case LiveMinute { Closed: true } minute when _shares.ContainsKey(minute.Symbol):
                PairOf(minute.Symbol).Put(minute);
                break;
            case LiveMinute { Closed: true } minute:
                PairOf(minute.Symbol).Put(minute);
                LastMinute = LastMinute is { } last && last >= minute.OpenTime ? last : minute.OpenTime;
                CoveredFrom = CoveredFrom is { } covered && covered <= minute.OpenTime ? covered : minute.OpenTime;
                break;
            case FeedGap { Feed: FeedNames.ShareMinutes }:
                break;
            case FeedGap gap:
                CoveredFrom = CoveredFrom is { } since && since >= gap.Until ? since : gap.Until;
                break;
            case LivePoint { Kind: LivePointKind.OpenInterest } point:
                PairOf(point.Symbol).OpenInterest = Newer(PairOf(point.Symbol).OpenInterest, point);
                PairOf(point.Symbol).Note(new OpenInterestPoint(point.Time, point.Value));
                break;
            case LivePoint { Kind: LivePointKind.FundingRate } point:
                PairOf(point.Symbol).Rate = Newer(PairOf(point.Symbol).Rate, point);
                break;
            case LivePoint { Kind: LivePointKind.FundingPayment } point:
                PairOf(point.Symbol).Pay(new FundingPayment(point.Time, point.Value));
                break;
            case MarketPairs listed:
                var keep = new HashSet<string>(listed.Pairs.Concat(listed.Shares).Select(pair => pair.Symbol), StringComparer.Ordinal);
                _kinds = listed.Pairs.DistinctBy(pair => pair.Symbol, StringComparer.Ordinal).ToDictionary(pair => pair.Symbol, pair => pair.Kind, StringComparer.Ordinal);
                _shares = listed.Shares.DistinctBy(share => share.Symbol, StringComparer.Ordinal).ToDictionary(share => share.Symbol, StringComparer.Ordinal);
                foreach (string symbol in _pairs.Keys.Where(symbol => !keep.Contains(symbol)).ToList())
                {
                    _pairs.Remove(symbol);
                }

                break;
        }
    }

    /// <summary>
    ///     Whether the candles with the close <paramref name="close" /> are closed for every pair (spec market-live-feed
    ///     «Момент закрытия свечи»): the clock passed the close and the delay, and the feed told a closed minute that ends at
    ///     the close or later — one with a volume of 0 too. A minute without trades may not come at all, so the last minute
    ///     of each pair is not awaited.
    /// </summary>
    public bool Closed(DateTimeOffset close)
    {
        return time.GetUtcNow() >= close + closeDelay && LastMinute is { } last && last + OneMinute >= close;
    }

    /// <summary>
    ///     Whether the feed told a closed minute that opens at <paramref name="moment" /> or later (task 25.1): a feed that
    ///     tells its minutes in the order of their open times, as a catch-up does, has then told the minute before the moment
    ///     of every pair.
    /// </summary>
    public bool Past(DateTimeOffset moment)
    {
        return LastMinute is { } last && last >= moment;
    }

    /// <summary>
    ///     Whether the book has the whole candle of <paramref name="timeframe" /> opened at <paramref name="open" />: the candle
    ///     is <see cref="Closed" /> and the book holds its minutes from its open on (task 19.3).
    /// </summary>
    public bool Holds(TimeSpan timeframe, DateTimeOffset open)
    {
        return CoveredFrom is { } covered && covered <= open && Closed(open + timeframe);
    }

    /// <summary>
    ///     The candle of <paramref name="timeframe" /> opened at <paramref name="open" />, built from the closed minutes of its
    ///     window as the service builds it; a minute with a volume of 0 is not among them. Null when the pair has no minute with
    ///     trades there. Its buy volume is the sum of those of its minutes, and missing when a minute with trades did not tell
    ///     one (change add-idea-score, spec market-live-feed «Объём покупок свечи из минут»).
    /// </summary>
    public ClosedCandle? Candle(string symbol, TimeSpan timeframe, DateTimeOffset open)
    {
        if (!_pairs.TryGetValue(symbol, out Pair? pair))
        {
            return null;
        }

        LiveMinute? first = null;
        decimal high = 0;
        decimal low = 0;
        decimal close = 0;
        decimal volume = 0;
        decimal? buyVolume = 0;
        foreach (LiveMinute minute in pair.Between(open, open + timeframe).Where(Traded))
        {
            buyVolume = buyVolume is { } sum && minute.BuyVolume is { } bought ? sum + bought : null;
            first ??= minute;
            high = minute == first ? minute.High : Math.Max(high, minute.High);
            low = minute == first ? minute.Low : Math.Min(low, minute.Low);
            close = minute.Close;
            volume += minute.Volume;
        }

        return first is null ? null : new ClosedCandle(open, open + timeframe, first.Open, high, low, close, volume, buyVolume);
    }

    /// <summary>
    ///     The candle of a share in a window of its trading calendar (change add-moex-shares, spec market-live-feed «Свеча
    ///     таймфрейма акции»): built from the closed minutes of the window by the rules of <see cref="Candle(string, TimeSpan, DateTimeOffset)" />,
    ///     closed at the end of the window, which may be shorter than the timeframe. Null without a minute with trades.
    /// </summary>
    public ClosedCandle? Candle(string symbol, TimeRange window)
    {
        return Candle(symbol, window.Until - window.From, window.From);
    }

    /// <summary>
    ///     The sum of the turnover of the closed minutes with trades of a pair opened in [<paramref name="from" />,
    ///     <paramref name="to" />): for a share the estimate of the market-data service, as the candles of its history sum it.
    /// </summary>
    public decimal Turnover(string symbol, DateTimeOffset from, DateTimeOffset to)
    {
        return Minutes(symbol, from, to).Sum(minute => minute.Turnover);
    }

    /// <summary>
    ///     The kind of a pair of the last set of pairs (change add-pump-events, design.md, decision 3); null for a share of
    ///     MOEX and for a symbol the set does not hold.
    /// </summary>
    public InstrumentKind? KindOf(string symbol)
    {
        return _kinds.TryGetValue(symbol, out InstrumentKind kind) ? kind : null;
    }

    /// <summary>
    ///     Whether the symbol is a share of the last set of shares (change add-moex-shares).
    /// </summary>
    public bool IsShare(string symbol)
    {
        return _shares.ContainsKey(symbol);
    }

    /// <summary>
    ///     Whether the book holds a minute of the instrument opened in [<paramref name="from" />, <paramref name="to" />), one
    ///     older than <see cref="Kept" /> too when it is the last minute of its day.
    /// </summary>
    public bool HoldsMinute(string symbol, DateTimeOffset from, DateTimeOffset to)
    {
        return _pairs.TryGetValue(symbol, out Pair? pair) && pair.Holds(from, to);
    }

    /// <summary>
    ///     The close of a session of a share the feed told no minute of, read from history (third round of add-moex-shares,
    ///     finding N5): after a restart the feed catches up 24 hours, and the close of Friday the changes of Monday are counted
    ///     against is older. It is kept as a minute without trades opened at <paramref name="minute" /> — the last minute of
    ///     that session: the last minute of its day unless the feed told that one or a later one, and the price of a share
    ///     with no minute yet. It takes no part in a candle or in a turnover and moves no clock of the feed. Not taken for a
    ///     symbol that is not a share of the set.
    /// </summary>
    public void Seed(string symbol, DateTimeOffset minute, decimal close)
    {
        if (_shares.ContainsKey(symbol))
        {
            PairOf(symbol).Seed(new LiveMinute(symbol, minute, close, close, close, close, Volume: 0, Turnover: 0));
        }
    }

    /// <summary>
    ///     The tickers of the shares of the last set of shares.
    /// </summary>
    public IReadOnlyList<string> Shares => [.. _shares.Keys.Order(StringComparer.Ordinal)];

    /// <summary>
    ///     The closed minutes with trades of a pair opened in [<paramref name="from" />, <paramref name="to" />), oldest first:
    ///     an open idea walks the minutes the minute path of a backtest has, and a minute with a volume of 0 is not one of them.
    /// </summary>
    public IEnumerable<LiveMinute> Minutes(string symbol, DateTimeOffset from, DateTimeOffset to)
    {
        return _pairs.TryGetValue(symbol, out Pair? pair) ? pair.Between(from, to).Where(Traded) : [];
    }

    /// <summary>
    ///     The last payment of a pair before <paramref name="moment" />, as a graph reads it at a close: a payment at the close
    ///     belongs to the next candle, as in a backtest (task 27.3, <c>PairCandles.Closed</c>).
    /// </summary>
    public FundingPayment? LastPayment(string symbol, DateTimeOffset moment)
    {
        return _pairs.TryGetValue(symbol, out Pair? pair) ? pair.Payments.LastOrDefault(payment => payment.Time < moment) : null;
    }

    /// <summary>
    ///     The last point of open interest of a pair with a time before <paramref name="moment" />, as the node «OI» reads it
    ///     at a close (change add-idea-score, spec market-live-feed «Точки OI в живых данных»): a point at the close belongs to
    ///     the next candle, as in a backtest; a point told after a close with a time before it is seen by the next candle.
    ///     The book keeps the points of the last <see cref="Kept" />.
    /// </summary>
    public OpenInterestPoint? LastOpenInterest(string symbol, DateTimeOffset moment)
    {
        return _pairs.TryGetValue(symbol, out Pair? pair) ? pair.InterestBefore(moment) : null;
    }

    /// <summary>
    ///     The close of the last minute with trades of a pair opened before <paramref name="time" />: the price a payment at
    ///     that time is counted at, as the minute path of a backtest prices it; null when the book has none.
    /// </summary>
    public decimal? CloseBefore(string symbol, DateTimeOffset time)
    {
        return _pairs.TryGetValue(symbol, out Pair? pair) ? pair.AtOrBefore(time - OneMinute, traded: true)?.Close : null;
    }

    /// <summary>
    ///     The payments of a pair the book keeps, oldest first.
    /// </summary>
    public IReadOnlyList<FundingPayment> Payments(string symbol)
    {
        return _pairs.TryGetValue(symbol, out Pair? pair) ? pair.Payments : [];
    }

    /// <summary>
    ///     The snapshot of a pair now (spec market-overview «Снимок рынка»); null for a pair without a minute. Its changes of
    ///     1, 4 and 24 hours and its turnover of 24 hours are those of its windows (change add-pair-window-stats, design.md,
    ///     decision 1), so a window of the pair page cannot part from its header.
    /// </summary>
    public MarketPair? Snapshot(string symbol)
    {
        if (!_pairs.TryGetValue(symbol, out Pair? pair) || pair.Last is not { } last)
        {
            return null;
        }

        bool isShare = _shares.TryGetValue(symbol, out Instrument? share);
        IReadOnlyList<PairWindow> windows = Windows(pair, last, isShare);
        PairWindow hour = windows.Single(window => window.Minutes == 60);
        PairWindow four = windows.Single(window => window.Minutes == 240);
        PairWindow day = windows[^1];
        if (isShare)
        {
            // A share (change add-moex-shares, spec market-overview «Снимок акции»): its last price in roubles, the changes by
            // the wall hours, the turnover of 24 hours, no open interest and no funding; out of the session the last values.
            return new MarketPair(symbol, last.Close, hour.Change, four.Change, day.Change, day.Turnover, null, null, null, null, time.GetUtcNow(), InstrumentKind.Moex)
            {
                Exchange = Exchange.TInvest,
                Share = share!.Share,
                Windows = windows
            };
        }

        IReadOnlyList<FundingPayment> payments = pair.Payments;
        DateTimeOffset? next = payments.Count >= 2 ? payments[^1].Time + (payments[^1].Time - payments[^2].Time) : null;
        return new MarketPair(
            symbol,
            last.Close,
            hour.Change,
            four.Change,
            day.Change,
            day.Turnover,
            pair.OpenInterest?.Value,
            pair.OpenInterest is { } interest ? interest.Value * last.Close : null,
            pair.Rate?.Value,
            next,
            time.GetUtcNow(),
            _kinds.GetValueOrDefault(symbol, InstrumentKind.Crypto))
        {
            Windows = windows
        };
    }

    // The windows of 5 minutes to 24 hours of a pair (change add-pair-window-stats, design.md, decisions 1–4; change
    // redesign-pair-page, decision 5). A window ends with the
    // close of the last minute and holds the minutes opened in (last − window, last]. Its change is from the minute at or
    // before the open of the last minute a window back — or, when the book of the pair begins no later than five minutes
    // after it, as right after the start (task 18.18), its first minute. The turnover, the volume and the buy volume of a pair
    // are empty with the change; those of a share are counted from its minutes with trades, as its turnover always was.
    private static PairWindow[] Windows(Pair pair, LiveMinute last, bool isShare)
    {
        DateTimeOffset end = last.OpenTime + OneMinute;

        // The minutes of the longest window, oldest first: each window sums the newest of them.
        LiveMinute[] minutes = [.. pair.Between(end - TimeSpan.FromMinutes(PairWindow.Lengths[^1]), end)];
        // A last point older than the grace before the end is a stale feed, not a still open interest (design.md, decision 3).
        OpenInterestPoint? newest = pair.InterestNewest is { } point && point.Time >= end - InterestStartGrace ? point : null;
        var windows = new PairWindow[PairWindow.Lengths.Count];
        for (int index = 0; index < windows.Length; index++)
        {
            int lengthMinutes = PairWindow.Lengths[index];
            var length = TimeSpan.FromMinutes(lengthMinutes);
            DateTimeOffset moment = last.OpenTime - length;
            LiveMinute? before = pair.AtOrBefore(moment) ?? (isShare ? pair.CloseAtOrBefore(moment) : null) ?? pair.FirstAfter(moment, BookStartGrace);
            decimal? change = before is { Close: > 0 } ? last.Close / before.Close - 1 : null;
            if (isShare)
            {
                // Third round of add-moex-shares, finding N5: a share the feed has told no minute of yet has the close read
                // from history as its price and no turnover to tell.
                windows[index] = pair.Told ? Sums(minutes, moment, change) with { Minutes = lengthMinutes } : new PairWindow(lengthMinutes, change, null, null, null, null, null);
                continue;
            }

            if (change is null)
            {
                windows[index] = new PairWindow(lengthMinutes, null, null, null, null, null, null);
                continue;
            }

            // The change of the open interest is over the window (change redesign-pair-page, design.md, decision 5): from the
            // point at its start, no older than the start by the grace, to the newest point, which lies inside the window and
            // is no older than the end by the grace, over a span of at least half the window. Otherwise the window has none —
            // one of 5 minutes after a point 12 minutes old, one of 15 minutes whose points are 4 minutes apart — and so no
            // status.
            DateTimeOffset start = end - length;
            OpenInterestPoint? atStart = pair.InterestAtOrBefore(start) is { } earlier && earlier.Time >= start - InterestStartGrace ? earlier : null;
            OpenInterestPoint? first = atStart ?? pair.InterestFirstAfter(start, InterestStartGrace);
            bool covered = newest is not null && first is not null && newest.Time > start && newest.Time - first.Time >= length * InterestCover;
            decimal? interest = covered && first is { Value: > 0 } ? newest!.Value / first.Value - 1 : null;
            decimal funding = pair.Payments.Where(payment => payment.Time > start && payment.Time <= end).Sum(payment => payment.Rate);
            windows[index] = Sums(minutes, moment, change) with { Minutes = lengthMinutes, OpenInterestChange = interest, FundingSum = funding };
        }

        return windows;
    }

    // The sums of the minutes with trades opened after the moment. The share of buys is over the minutes that told their buy
    // volume, and only when they hold at least 90 % of the volume of the window (design.md, decision 2). The net buys — the
    // turnover the buyers started less that the sellers started, the turnover of a minute split by the share of its volume
    // the buyers started — are over the same minutes and empty with the share (change redesign-pair-page, spec pair-windows
    // «Чистые покупки в окне»).
    private static PairWindow Sums(LiveMinute[] minutes, DateTimeOffset moment, decimal? change)
    {
        decimal turnover = 0;
        decimal volume = 0;
        decimal known = 0;
        decimal bought = 0;
        decimal net = 0;
        for (int index = minutes.Length - 1; index >= 0 && minutes[index].OpenTime > moment; index--)
        {
            LiveMinute minute = minutes[index];
            if (!Traded(minute))
            {
                continue;
            }

            turnover += minute.Turnover;
            volume += minute.Volume;
            if (minute.BuyVolume is { } buy)
            {
                known += minute.Volume;
                bought += buy;
                net += minute.Turnover * (2 * buy / minute.Volume - 1);
            }
        }

        decimal? share = volume > 0 && known > 0 && known >= volume * BuyShareCover ? bought / known : null;
        return new PairWindow(0, change, turnover, volume, share, null, null) { NetBuys = share is null ? null : net };
    }

    private Pair PairOf(string symbol)
    {
        if (!_pairs.TryGetValue(symbol, out Pair? pair))
        {
            pair = new Pair();
            _pairs.Add(symbol, pair);
        }

        return pair;
    }

    // A minute with trades: the service tells a minute without them with a volume of 0, as history does (HistoryCandle.HasTrades).
    private static bool Traded(LiveMinute minute)
    {
        return minute.Volume > 0;
    }

    private static LivePoint Newer(LivePoint? held, LivePoint point)
    {
        return held is not null && held.Time > point.Time ? held : point;
    }

    // The minutes of one pair in a ring by the minute of their open time: a minute that comes again takes its own slot,
    // and an old one is overwritten by one a ring later.
    private sealed class Pair
    {
        private static readonly int Size = (int)(Kept.Ticks / TimeSpan.TicksPerMinute);

        // How many days of the last minute of a day are kept (second round, finding 5): enough for a long weekend.
        private const int ClosesKept = 16;

        private readonly LiveMinute?[] _ring = new LiveMinute?[Size];

        // The last minute of each day of UTC told, the newest days only: the close of a session before, which the ring of
        // 25 hours no longer holds on Monday. Read for the snapshot of a share only.
        private readonly SortedList<DateOnly, LiveMinute> _closes = [];
        private readonly List<FundingPayment> _payments = [];
        private readonly List<OpenInterestPoint> _interest = [];

        public LiveMinute? Last { get; private set; }

        // Whether the feed told a minute of the pair: a close read from history alone is not one.
        public bool Told { get; private set; }

        public LivePoint? OpenInterest { get; set; }

        public LivePoint? Rate { get; set; }

        public IReadOnlyList<FundingPayment> Payments => _payments;

        public void Put(LiveMinute minute)
        {
            if (Last is { } last && minute.OpenTime <= last.OpenTime - Kept)
            {
                return;
            }

            Told = true;
            _ring[Slot(minute.OpenTime)] = minute;
            if (Last is null || minute.OpenTime >= Last.OpenTime)
            {
                Last = minute;
            }

            var day = DateOnly.FromDateTime(minute.OpenTime.UtcDateTime);
            if (!_closes.TryGetValue(day, out LiveMinute? close) || close.OpenTime <= minute.OpenTime)
            {
                _closes[day] = minute;
                while (_closes.Count > ClosesKept)
                {
                    _closes.RemoveAt(0);
                }
            }
        }

        // A close read from history (third round, finding N5): the last minute of its day when the feed told none of that
        // day at its time or later, and the last minute of a pair that has none. A minute the feed told is never replaced,
        // and the minutes of the ring are those of the feed alone but for a pair that has no minute yet.
        public void Seed(LiveMinute minute)
        {
            var day = DateOnly.FromDateTime(minute.OpenTime.UtcDateTime);
            if (!_closes.TryGetValue(day, out LiveMinute? close) || close.OpenTime < minute.OpenTime)
            {
                _closes[day] = minute;
                while (_closes.Count > ClosesKept)
                {
                    _closes.RemoveAt(0);
                }
            }

            if (Last is null)
            {
                _ring[Slot(minute.OpenTime)] = minute;
                Last = minute;
            }
        }

        // Whether a minute opened in [from, to) is held: among the minutes kept, or as the last minute of its day.
        public bool Holds(DateTimeOffset from, DateTimeOffset to)
        {
            return _closes.Values.Any(minute => minute.OpenTime >= from && minute.OpenTime < to) || Between(from, to).Any();
        }

        // The last minute of a day at or before the moment, among the days kept; null when there is none.
        public LiveMinute? CloseAtOrBefore(DateTimeOffset moment)
        {
            for (int index = _closes.Count - 1; index >= 0; index--)
            {
                if (_closes.Values[index].OpenTime <= moment)
                {
                    return _closes.Values[index];
                }
            }

            return null;
        }

        public void Pay(FundingPayment payment)
        {
            int index = _payments.FindIndex(held => held.Time >= payment.Time);
            if (index >= 0 && _payments[index].Time == payment.Time)
            {
                _payments[index] = payment;
            }
            else
            {
                _payments.Insert(index < 0 ? _payments.Count : index, payment);
            }

            DateTimeOffset newest = _payments[^1].Time;
            _payments.RemoveAll(held => held.Time < newest - PaymentsKept);
        }

        // The points in the order of their time, one a time; those older than the kept time before the newest go.
        public void Note(OpenInterestPoint point)
        {
            int index = _interest.FindLastIndex(held => held.Time <= point.Time);
            if (index >= 0 && _interest[index].Time == point.Time)
            {
                _interest[index] = point;
            }
            else
            {
                _interest.Insert(index + 1, point);
            }

            DateTimeOffset newest = _interest[^1].Time;
            int old = _interest.FindIndex(held => held.Time >= newest - Kept);
            if (old > 0)
            {
                _interest.RemoveRange(0, old);
            }
        }

        public OpenInterestPoint? InterestNewest => _interest.Count > 0 ? _interest[^1] : null;

        // The last point with a time at or before the moment (change add-pair-window-stats, design.md, decision 3).
        public OpenInterestPoint? InterestAtOrBefore(DateTimeOffset moment)
        {
            for (int index = _interest.Count - 1; index >= 0; index--)
            {
                if (_interest[index].Time <= moment)
                {
                    return _interest[index];
                }
            }

            return null;
        }

        // The first point with a time after the moment and no later than the grace after it.
        public OpenInterestPoint? InterestFirstAfter(DateTimeOffset moment, TimeSpan grace)
        {
            foreach (OpenInterestPoint point in _interest)
            {
                if (point.Time > moment)
                {
                    return point.Time <= moment + grace ? point : null;
                }
            }

            return null;
        }

        public OpenInterestPoint? InterestBefore(DateTimeOffset moment)
        {
            for (int index = _interest.Count - 1; index >= 0; index--)
            {
                if (_interest[index].Time < moment)
                {
                    return _interest[index];
                }
            }

            return null;
        }

        public IEnumerable<LiveMinute> Between(DateTimeOffset from, DateTimeOffset to)
        {
            if (Last is not { } last)
            {
                yield break;
            }

            DateTimeOffset start = from > last.OpenTime - Kept ? from : last.OpenTime - Kept + OneMinute;
            for (DateTimeOffset open = Floor(start); open < to && open <= last.OpenTime; open += OneMinute)
            {
                if (open >= from && _ring[Slot(open)] is { } minute && minute.OpenTime == open)
                {
                    yield return minute;
                }
            }
        }

        // The first minute opened after the moment and no later than the grace after it, among those kept.
        public LiveMinute? FirstAfter(DateTimeOffset moment, TimeSpan grace)
        {
            for (DateTimeOffset open = Floor(moment) + OneMinute; open <= moment + grace; open += OneMinute)
            {
                if (_ring[Slot(open)] is { } minute && minute.OpenTime == open)
                {
                    return minute;
                }
            }

            return null;
        }

        // The last minute opened at or before the moment, among those kept; with traded, the last such minute with trades.
        // The snapshot reads a minute without trades too: its close is the last price the service tells.
        public LiveMinute? AtOrBefore(DateTimeOffset moment, bool traded = false)
        {
            if (Last is not { } last)
            {
                return null;
            }

            for (DateTimeOffset open = Floor(moment); open > last.OpenTime - Kept; open -= OneMinute)
            {
                if (_ring[Slot(open)] is { } minute && minute.OpenTime == open && (!traded || Traded(minute)))
                {
                    return minute;
                }
            }

            return null;
        }

        private static int Slot(DateTimeOffset open)
        {
            long minute = open.UtcTicks / TimeSpan.TicksPerMinute;
            return (int)(((minute % Size) + Size) % Size);
        }

        private static DateTimeOffset Floor(DateTimeOffset moment)
        {
            return new DateTimeOffset(moment.UtcTicks - (moment.UtcTicks % TimeSpan.TicksPerMinute), TimeSpan.Zero);
        }
    }
}
