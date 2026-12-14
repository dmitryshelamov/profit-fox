using System.Globalization;
using System.Net;
using System.Text.Json;

using Google.Protobuf.WellKnownTypes;

using Grpc.Core;
using Grpc.Net.Client;

using Microsoft.Extensions.Logging;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Infrastructure.Clients.MarketData.Protos;

namespace ProfitFox.Infrastructure.Clients.MarketData;

/// <summary>
///     Recent history over the REST of the market-data service (change add-ideas-and-market, design.md, decision 4; the
///     contract of task 18.1):
///     <list type="bullet">
///         <item>
///             <c>GET api/instruments/{id}/candles?interval=&amp;from=&amp;to=</c> — the window <c>[from, to)</c> on the
///             boundaries of the interval in UTC, both moments required, at most 1000 candles, no <c>limit</c>;
///         </item>
///         <item>
///             <c>GET api/instruments/{id}/funding-payments?from=&amp;to=</c> and <c>GET api/instruments/{id}/open-interest?from=&amp;to=</c>
///             — at most 1000 points an answer, read on from <c>continueFrom</c>; the open interest is a point every 5 minutes.
///         </item>
///         <item>
///             <c>GET api/instruments/{id}/liquidations?from=&amp;to=[&amp;interval=]</c> — the stored minutes, or with
///             <c>interval</c> (<c>5m</c> to <c>1d</c>) their sums by interval, in <c>minutes</c>, each with
///             <c>longs</c>, <c>shorts</c> and <c>isValid</c>; at most 1000 rows, read on from <c>continueFrom</c> (change
///             redesign-pair-page, design.md, decision 3).
///         </item>
///         <item>
///             <c>GET api/instruments/{id}/funding-rate?from=&amp;to=&amp;interval=</c> — the rate of the next payment, the last
///             point of each interval at its open, in <c>points</c>; at most 1000, read on from <c>continueFrom</c>.
///         </item>
///     </list>
///     A candle carries <c>sidedVolume</c> and <c>sidedBuyVolume</c> when the service tells them (v24, change
///     redesign-pair-page, group 12). The client turns «the newest N candles before a moment» into the aligned window itself. Numbers come as JSON numbers;
///     strings are read too. An answer <c>202</c> or <c>"loading": true</c> says the service is still loading the history
///     of the pair. With a gRPC channel, the open interest of the days before the start of the current UTC day comes from
///     one call of <c>OpenInterestFeed.History</c>, which refuses a window that ends after it (task 18.2), and only the
///     current day from the REST; when History refuses or fails, it is asked again with the end a day earlier and the REST
///     reads the tail (tasks 19.7, 20.7), and when it refuses again the answer is that the history loads, without points
///     and without the REST: the page asks again by its own timer (task 21.2). The page of a pair gives its steps: each call
///     of History and the read of the REST run under its limit, and one out of time ends the read (task 23.2).
/// </summary>
public sealed class RestRecentHistory(HttpClient http, GrpcChannel? channel = null, TimeProvider? time = null, ILogger? logger = null) : IRecentHistory
{
    /// <summary>
    ///     The most candles or points one answer gives.
    /// </summary>
    public const int MaxLimit = 1000;

    // How often the journal tells that History refused the open interest twice, for each reason (task 21.2).
    private static readonly TimeSpan WarningEvery = TimeSpan.FromMinutes(1);

    // When the journal last told each reason of two refusals of History.
    private readonly Dictionary<string, DateTimeOffset> _warned = new(StringComparer.Ordinal);
    private readonly Lock _warnedLock = new();

    /// <summary>
    ///     The newest <paramref name="limit" /> candles before <paramref name="before" />, oldest first. The service refuses a
    ///     window of more than <see cref="MaxLimit" /> candles, so a deeper one (a warm-up of a trend of 1199 closes of 4h) is
    ///     read in windows of at most <see cref="MaxLimit" />, oldest first; one that is still loading makes the whole read so.
    /// </summary>
    public async Task<RecentRead<HistoryCandle>> Candles(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation)
    {
        DateTimeOffset to = Floor(before, interval);
        DateTimeOffset from = to - (interval * Math.Max(limit, 1));
        (RecentRead<HistoryCandle> read, IReadOnlyList<Domain.ValueObjects.MarketData.TimeRange>? covered) = await Window(instrumentId, interval, from, to, cancellation);
        return read.Loading ? RecentRead<HistoryCandle>.StillLoading : read with { Coverage = covered };
    }

    /// <summary>
    ///     The last <paramref name="limit" /> candles of a share (design.md, decision 11): the window starts where the calendar
    ///     counts <paramref name="limit" /> windows back from <paramref name="before" />, the candles of the service of each
    ///     run of days are read in windows of at most <see cref="MaxLimit" />, and the last <paramref name="limit" /> assembled
    ///     ones are given. <see cref="RecentRead{T}.Missing" /> counts the windows short at the start of the page only: those
    ///     before the start of the calendar, and the earliest windows nothing covers when the page before them is not covered
    ///     either (fourth round, finding N6).
    /// </summary>
    public async Task<RecentRead<HistoryCandle>> ShareCandles(string instrumentId, TradingCalendar calendar, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation)
    {
        int wanted = Math.Max(limit, 1);
        DateTimeOffset from = calendar.Back(before, interval, wanted);
        bool loading = false;
        bool told = true;

        async Task<HistoryRead<HistoryCandle>> Page(DateTimeOffset start, DateTimeOffset end)
        {
            return await Application.Services.MarketData.ShareCandles.Read(
                calendar,
                interval,
                start,
                end,
                async (source, windowStart, windowEnd, token) =>
                {
                    if (loading)
                    {
                        return new HistoryRead<HistoryCandle>([], []);
                    }

                    (RecentRead<HistoryCandle> part, IReadOnlyList<Domain.ValueObjects.MarketData.TimeRange>? covered) = await Window(instrumentId, source, windowStart, windowEnd, token);
                    loading |= part.Loading;
                    told &= covered is not null;
                    return new HistoryRead<HistoryCandle>(covered ?? [new Domain.ValueObjects.MarketData.TimeRange(windowStart, windowEnd)], part.Items);
                },
                cancellation);
        }

        HistoryRead<HistoryCandle> read = await Page(from, before);
        if (loading)
        {
            return RecentRead<HistoryCandle>.StillLoading;
        }

        HistoryCandle[] candles = [.. read.Items.TakeLast(wanted)];
        // Second round, finding 9: what is missing is the windows the history of the service or the
        // calendar does not reach, not the windows without trades of a quiet share — those are covered and give no candle.
        // Third round, finding N1: and only at the start of the page — the windows the calendar does not have before it and
        // the earliest windows nothing covers. A window not covered yet at the fresh edge, or in a hole in the middle, has
        // no candle and is not missing: there is history before it. Without the coverage in an answer, the candles short
        // of the limit are missing.
        int missing = wanted - candles.Length;
        if (told)
        {
            IReadOnlyList<Domain.ValueObjects.MarketData.TimeRange> windows = [.. calendar.Windows(from, before, interval).Where(window => window.Until <= before)];
            int uncovered = windows.TakeWhile(window => !read.Coverage.Any(range => range.Contains(window.From, window.Until))).Count();
            int beforeCalendar = wanted - Math.Min(wanted, windows.Count);
            DateTimeOffset earlier = calendar.Back(from, interval, wanted);
            if (uncovered > 0 && beforeCalendar == 0 && earlier < from)
            {
                // Fourth round, finding N6: the earliest windows nothing covers may be a hole that starts before the page, not
                // the start of the history. The page before them tells: anything covered there is history before a hole, and
                // its candles fill the page, so the next page starts before the hole; nothing covered — the start. A hole
                // longer than this page and the one before still looks like the start.
                HistoryRead<HistoryCandle> previous = await Page(earlier, from);
                if (loading)
                {
                    return RecentRead<HistoryCandle>.StillLoading;
                }

                if (told && calendar.Windows(earlier, from, interval).Any(window => previous.Coverage.Any(range => range.Contains(window.From, window.Until))))
                {
                    uncovered = 0;
                    candles = [.. previous.Items.Concat(read.Items).TakeLast(wanted)];
                }
            }

            missing = beforeCalendar + uncovered;
        }

        return new RecentRead<HistoryCandle>(Loading: false, candles) { Missing = missing };
    }

    // The candles of [from, to) on the boundaries of the interval, in windows of at most MaxLimit, with what the service
    // says it covers (its «covered»; null when an answer does not say); one that is still loading makes the whole read so.
    private async Task<(RecentRead<HistoryCandle> Read, IReadOnlyList<Domain.ValueObjects.MarketData.TimeRange>? Covered)> Window(string instrumentId, TimeSpan interval, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
    {
        string path = $"api/instruments/{Uri.EscapeDataString(instrumentId)}/candles?interval={Interval(interval)}";
        List<HistoryCandle> candles = [];
        List<Domain.ValueObjects.MarketData.TimeRange> covered = [];
        bool told = true;
        for (DateTimeOffset start = from; start < to; start += interval * MaxLimit)
        {
            DateTimeOffset end = start + (interval * MaxLimit) < to ? start + (interval * MaxLimit) : to;
            RecentRead<HistoryCandle> read = await Read(path, "candles", start, end, Candle, cancellation, root =>
            {
                if (root.TryGetProperty("covered", out JsonElement ranges) && ranges.ValueKind == JsonValueKind.Array)
                {
                    covered.AddRange(ranges.EnumerateArray().Select(range => new Domain.ValueObjects.MarketData.TimeRange(Time(range, "from"), Time(range, "until"))).Where(range => range.Until > range.From));
                }
                else
                {
                    told = false;
                }
            });
            if (read.Loading)
            {
                return (RecentRead<HistoryCandle>.StillLoading, null);
            }

            candles.AddRange(read.Items);
        }

        return (new RecentRead<HistoryCandle>(Loading: false, candles), told ? covered : null);
    }

    private static HistoryCandle Candle(JsonElement item)
    {
        return new HistoryCandle(
            Time(item, "openTime"),
            Number(item, "open")!,
            Number(item, "high")!,
            Number(item, "low")!,
            Number(item, "close")!,
            Number(item, "volume")!,
            Number(item, "turnover"),
            Number(item, "buyVolume"))
        {
            // From v24 the service tells the volume of the minutes of the candle whose buy volume is known and their buy
            // volume (change redesign-pair-page, group 12); an older one does not.
            SidedVolume = Number(item, "sidedVolume"),
            SidedBuyVolume = Number(item, "sidedBuyVolume")
        };
    }

    public async Task<RecentRead<HistoryPayment>> Funding(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
    {
        string path = $"api/instruments/{Uri.EscapeDataString(instrumentId)}/funding-payments";
        return await Read(path, "points", from, to, item => new HistoryPayment(Time(item, "time"), Number(item, "fundingRate")!), cancellation);
    }

    /// <summary>
    ///     The points of 5 minutes of the window of <paramref name="limit" /> intervals before <paramref name="before" />,
    ///     reduced to one per interval: the last point of the interval, at the open of the interval. The days before the
    ///     current UTC day come from <c>OpenInterestFeed.History</c> when there is a channel, the current day from the REST.
    /// </summary>
    public async Task<RecentRead<OpenInterestPoint>> OpenInterest(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation, IReadSteps? steps = null)
    {
        (DateTimeOffset from, DateTimeOffset to) = Window(interval, before, limit);
        RecentRead<OpenInterestPoint> read = await RawPoints(InterestSeries, instrumentId, from, to, steps, cancellation);
        return read.Loading ? read : new RecentRead<OpenInterestPoint>(Loading: false, PerInterval(read.Items, interval));
    }

    /// <summary>
    ///     The last point of open interest of each of the <paramref name="count" /> intervals before <paramref name="before" />
    ///     with its own time, oldest first (change add-idea-score, design.md, decision 6): the warm-up of a graph with the node
    ///     «OI» sees the point a backtest sees. An interval without a point has none. Read as the candles are, in windows of at
    ///     most <see cref="MaxLimit" /> intervals; one that is still loading makes the whole read so. With
    ///     <paramref name="steps" />, each attempt of each window runs under the limit of the page of a pair (change
    ///     redesign-pair-page, review of group 8).
    /// </summary>
    public async Task<RecentRead<OpenInterestPoint>> OpenInterestPoints(string instrumentId, TimeSpan interval, DateTimeOffset before, int count, CancellationToken cancellation, IReadSteps? steps = null)
    {
        DateTimeOffset to = Floor(before, interval);
        DateTimeOffset from = to - (interval * Math.Max(count, 1));
        List<OpenInterestPoint> points = [];
        for (DateTimeOffset start = from; start < to; start += interval * MaxLimit)
        {
            DateTimeOffset end = start + (interval * MaxLimit) < to ? start + (interval * MaxLimit) : to;
            RecentRead<OpenInterestPoint> read = await RawPoints(InterestSeries, instrumentId, start, end, steps, cancellation);
            if (read.Loading)
            {
                return RecentRead<OpenInterestPoint>.StillLoading;
            }

            points.AddRange(LastOfInterval(read.Items, interval));
        }

        return new RecentRead<OpenInterestPoint>(Loading: false, points);
    }

    /// <inheritdoc />
    public Task<RecentRead<LongShortPoint>> LongShortPoints(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
    {
        return RawPoints(LongShortSeries, instrumentId, from, to, steps, cancellation);
    }

    /// <summary>
    ///     The points of 5 minutes of the window of <paramref name="limit" /> intervals before <paramref name="before" /> and of
    ///     the interval before it, as candles (change redesign-pair-page, spec pair-indicators «OI свечами»): the interval
    ///     before opens the first candle. Read as <see cref="OpenInterest" />: the past days from History, today from the REST.
    /// </summary>
    public async Task<RecentRead<OpenInterestCandle>> OpenInterestCandles(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation, IReadSteps? steps = null)
    {
        (DateTimeOffset from, DateTimeOffset to) = Window(interval, before, limit);
        RecentRead<OpenInterestPoint> read = await RawPoints(InterestSeries, instrumentId, from - interval, to, steps, cancellation);
        return read.Loading
            ? RecentRead<OpenInterestCandle>.StillLoading
            : new RecentRead<OpenInterestCandle>(Loading: false, Application.Services.Market.OpenInterestCandles.Of(read.Items, interval, from));
    }

    /// <inheritdoc />
    public async Task<RecentRead<FundingRatePoint>> FundingRates(string instrumentId, TimeSpan interval, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
    {
        string path = $"api/instruments/{Uri.EscapeDataString(instrumentId)}/funding-rate?interval={Interval(interval)}";
        Task<RecentRead<FundingRatePoint>> Rates(CancellationToken token)
        {
            return Read(path, "points", from, to, item => new FundingRatePoint(Time(item, "time"), Fraction(Number(item, "fundingRate")!)), token);
        }

        return steps is null ? await Rates(cancellation) : await steps.Run("funding-rate", Rates, cancellation);
    }

    /// <inheritdoc />
    public Task<RecentRead<LiquidationSum>> LiquidationMinutes(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
    {
        return Liquidations($"api/instruments/{Uri.EscapeDataString(instrumentId)}/liquidations", from, to, steps, cancellation);
    }

    /// <inheritdoc />
    public Task<RecentRead<LiquidationSum>> LiquidationSums(string instrumentId, TimeSpan interval, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
    {
        return Liquidations($"api/instruments/{Uri.EscapeDataString(instrumentId)}/liquidations?interval={Interval(interval)}", from, to, steps, cancellation);
    }

    // The rows of the liquidations of a window, read on from continueFrom (change redesign-pair-page, task 5.1): a minute or
    // an interval with the longs and shorts apart and isValid; the whole read is one step of the page.
    private async Task<RecentRead<LiquidationSum>> Liquidations(string path, DateTimeOffset from, DateTimeOffset to, IReadSteps? steps, CancellationToken cancellation)
    {
        return steps is null
            ? await Read(path, "minutes", from, to, Liquidation, cancellation)
            : await steps.Run("liquidations", token => Read(path, "minutes", from, to, Liquidation, token), cancellation);
    }

    private static LiquidationSum Liquidation(JsonElement item)
    {
        return new LiquidationSum(Time(item, "time"), Side(item.GetProperty("longs")), Side(item.GetProperty("shorts")), !item.TryGetProperty("isValid", out JsonElement valid) || valid.ValueKind != JsonValueKind.False);
    }

    private static LiquidationSide Side(JsonElement side)
    {
        return new LiquidationSide(
            Fraction(Number(side, "volume") ?? "0"),
            Fraction(Number(side, "turnover") ?? "0"),
            side.TryGetProperty("count", out JsonElement count) && count.ValueKind == JsonValueKind.Number ? count.GetInt32() : 0);
    }

    // The open interest as a series of points of 5 minutes.
    private PointSeries<OpenInterestPoint> InterestSeries => new PointSeries<OpenInterestPoint>("oi", "the open interest", StoredPoints, Points);

    // The long/short ratio as a series of points of 5 minutes (change redesign-pair-page, design.md, decision 3).
    private PointSeries<LongShortPoint> LongShortSeries => new PointSeries<LongShortPoint>("long-short", "the long/short ratio", StoredLongShort, RestLongShort);

    /// <summary>
    ///     A series of points every five minutes the service keeps (change redesign-pair-page, design.md, decision 3): the open
    ///     interest and the long/short ratio. <see cref="Name" /> names the attempts of a read under the limit of the page,
    ///     <see cref="What" /> the series in the journal; the stored points of past days come from <see cref="Stored" />, a
    ///     <c>History</c> call, those of the current day from <see cref="Rest" />.
    /// </summary>
    private sealed record PointSeries<T>(
        string Name,
        string What,
        Func<string, DateTimeOffset, DateTimeOffset, CancellationToken, Task<IReadOnlyList<T>>> Stored,
        Func<string, DateTimeOffset, DateTimeOffset, CancellationToken, Task<RecentRead<T>>> Rest);

    // The points of 5 minutes of a series at times in [from, to): the days before the current UTC day from History when there
    // is a channel, the rest from the REST.
    private async Task<RecentRead<T>> RawPoints<T>(PointSeries<T> series, string instrumentId, DateTimeOffset from, DateTimeOffset to, IReadSteps? steps, CancellationToken cancellation)
    {
        List<T> points = [];
        DateTimeOffset rest = from;
        if (channel is not null)
        {
            DateTimeOffset today = Floor((time ?? TimeProvider.System).GetUtcNow(), TimeSpan.FromDays(1));
            if (from < today)
            {
                // History refused the window — near midnight the clock of the bench may be ahead of that of the service, whose
                // day has not begun yet (task 19.7) — so it is asked again with the end a day earlier, and the REST reads the
                // tail after it (task 20.7); a window no longer than a day after the refusal is read by the REST whole. Refused
                // again, the window is not read from the REST at all — a thousand days of 1d are 288 000 points, and a part
                // of the window given as the whole would hide the rest from the page — and the answer is that it loads: the
                // page asks again by its own timer (task 21.2).
                DateTimeOffset end = to < today ? to : today;
                DateTimeOffset earlier = end - TimeSpan.FromDays(1);
                Stored<T> first = await TryStoredPoints(series, instrumentId, from, end, steps, cancellation);
                if (first.Points is { } stored)
                {
                    points.AddRange(stored);
                    rest = end;
                }
                else if (earlier > from)
                {
                    Stored<T> second = await TryStoredPoints(series, instrumentId, from, earlier, steps, cancellation);
                    if (second.Points is not { } older)
                    {
                        WarnRefusedTwice(series.What, instrumentId, from, earlier, second.Reason!);
                        return new RecentRead<T>(Loading: true, []);
                    }

                    points.AddRange(older);
                    rest = earlier;
                }
            }
        }

        if (rest < to)
        {
            RecentRead<T> current = steps is null
                ? await series.Rest(instrumentId, rest, to, cancellation)
                : await steps.Run($"{series.Name}-rest", token => series.Rest(instrumentId, rest, to, token), cancellation);
            if (current.Loading)
            {
                return current;
            }

            points.AddRange(current.Items);
        }

        return new RecentRead<T>(Loading: false, points);
    }

    // The stored points of [from, to), or the reason History refused or failed. An attempt out of the time of the page is
    // not a refusal (task 23.2): it goes up, and the page is answered that the open interest loads.
    private static async Task<Stored<T>> TryStoredPoints<T>(PointSeries<T> series, string instrumentId, DateTimeOffset from, DateTimeOffset to, IReadSteps? steps, CancellationToken cancellation)
    {
        try
        {
            IReadOnlyList<T> points = steps is null
                ? await series.Stored(instrumentId, from, to, cancellation)
                : await steps.Run($"{series.Name}-history", token => series.Stored(instrumentId, from, to, token), cancellation);
            return new Stored<T>(points, null);
        }
        catch (HistoryUnavailableException exception)
        {
            return new Stored<T>(null, exception.Reason);
        }
    }

    // Two refusals of History go to the journal no more than once a minute for each reason (task 21.2): every page of every
    // pair asks again in 5 seconds while History refuses.
    private void WarnRefusedTwice(string what, string instrumentId, DateTimeOffset from, DateTimeOffset to, string reason)
    {
        if (logger is null)
        {
            return;
        }

        DateTimeOffset now = (time ?? TimeProvider.System).GetUtcNow();
        lock (_warnedLock)
        {
            if (_warned.TryGetValue(reason, out DateTimeOffset last) && now - last < WarningEvery)
            {
                return;
            }

            _warned[reason] = now;
        }

        logger.LogWarning(
            "History refused {What} of {Instrument} twice, the second time for [{From:O}, {To:O}): {Reason}. The page is answered that it loads and asks again; the same reason is not written again for a minute.",
            what,
            instrumentId,
            from,
            to,
            reason);
    }

    // The points History gave, or the reason it refused.
    private sealed record Stored<T>(IReadOnlyList<T>? Points, string? Reason);

    /// <summary>
    ///     The stored points of open interest of past days at times in [<paramref name="from" />, <paramref name="to" />)
    ///     from one call of <c>OpenInterestFeed.History</c>, oldest first.
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The service did not answer or refused the window.</exception>
    private async Task<IReadOnlyList<OpenInterestPoint>> StoredPoints(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
    {
        var client = new OpenInterestFeed.OpenInterestFeedClient(channel);
        var request = new OpenInterestHistoryRequest { From = Timestamp.FromDateTimeOffset(from), To = Timestamp.FromDateTimeOffset(to) };
        request.InstrumentIds.Add(instrumentId);
        List<OpenInterestPoint> points = [];
        try
        {
            using AsyncServerStreamingCall<OpenInterestHistoryItem> call = client.History(request, cancellationToken: cancellation);
            await foreach (OpenInterestHistoryItem item in call.ResponseStream.ReadAllAsync(cancellation))
            {
                if (item.ItemCase == OpenInterestHistoryItem.ItemOneofCase.Point && item.Point.InstrumentId == instrumentId)
                {
                    points.Add(new OpenInterestPoint(item.Point.Time.ToDateTimeOffset(), decimal.Parse(item.Point.OpenInterest, NumberStyles.Float, CultureInfo.InvariantCulture)));
                }
            }
        }
        catch (RpcException exception) when (exception.StatusCode is not StatusCode.Cancelled)
        {
            string reason = $"The market-data service answered {exception.StatusCode} to the history of open interest";
            throw new HistoryUnavailableException($"{reason}: {exception.Status.Detail}", exception, reason: reason);
        }

        return points;
    }

    /// <summary>
    ///     The stored points of the long/short ratio of past days at times in [<paramref name="from" />, <paramref name="to" />)
    ///     from one call of <c>LongShortRatioFeed.History</c>, oldest first (change redesign-pair-page).
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The service did not answer or refused the window.</exception>
    private async Task<IReadOnlyList<LongShortPoint>> StoredLongShort(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
    {
        var client = new LongShortRatioFeed.LongShortRatioFeedClient(channel);
        var request = new LongShortRatioHistoryRequest { From = Timestamp.FromDateTimeOffset(from), To = Timestamp.FromDateTimeOffset(to) };
        request.InstrumentIds.Add(instrumentId);
        List<LongShortPoint> points = [];
        try
        {
            using AsyncServerStreamingCall<LongShortRatioHistoryItem> call = client.History(request, cancellationToken: cancellation);
            await foreach (LongShortRatioHistoryItem item in call.ResponseStream.ReadAllAsync(cancellation))
            {
                if (item.ItemCase == LongShortRatioHistoryItem.ItemOneofCase.Point && item.Point.InstrumentId == instrumentId)
                {
                    points.Add(new LongShortPoint(item.Point.Time.ToDateTimeOffset(), Fraction(item.Point.Long), Fraction(item.Point.Short)));
                }
            }
        }
        catch (RpcException exception) when (exception.StatusCode is not StatusCode.Cancelled)
        {
            string reason = $"The market-data service answered {exception.StatusCode} to the history of the long/short ratio";
            throw new HistoryUnavailableException($"{reason}: {exception.Status.Detail}", exception, reason: reason);
        }

        return points;
    }

    // The points of the long/short ratio of [from, to) from the REST, a point every 5 minutes (change redesign-pair-page).
    private async Task<RecentRead<LongShortPoint>> RestLongShort(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
    {
        string path = $"api/instruments/{Uri.EscapeDataString(instrumentId)}/long-short-ratio";
        return await Read(path, "points", from, to, item => new LongShortPoint(Time(item, "time"), Fraction(Number(item, "long")!), Fraction(Number(item, "short")!)), cancellation);
    }

    private static decimal Fraction(string text)
    {
        return decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    /// <summary>
    ///     The points of open interest at times in [<paramref name="from" />, <paramref name="to" />), oldest first, as the
    ///     service keeps them: one every 5 minutes.
    /// </summary>
    public async Task<RecentRead<OpenInterestPoint>> Points(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
    {
        string path = $"api/instruments/{Uri.EscapeDataString(instrumentId)}/open-interest";
        return await Read(
            path,
            "points",
            from,
            to,
            item => new OpenInterestPoint(Time(item, "time"), decimal.Parse(Number(item, "openInterest")!, NumberStyles.Float, CultureInfo.InvariantCulture)),
            cancellation);
    }

    /// <summary>
    ///     The last point of each interval with its own time, oldest first (change add-idea-score).
    /// </summary>
    public static IReadOnlyList<OpenInterestPoint> LastOfInterval(IEnumerable<OpenInterestPoint> points, TimeSpan interval)
    {
        var last = new SortedDictionary<DateTimeOffset, OpenInterestPoint>();
        foreach (OpenInterestPoint point in points)
        {
            DateTimeOffset open = Floor(point.Time, interval);
            if (!last.TryGetValue(open, out OpenInterestPoint? held) || held.Time <= point.Time)
            {
                last[open] = point;
            }
        }

        return [.. last.Values];
    }

    /// <summary>
    ///     The last point of each interval, at the open of the interval, oldest first.
    /// </summary>
    public static IReadOnlyList<OpenInterestPoint> PerInterval(IEnumerable<OpenInterestPoint> points, TimeSpan interval)
    {
        return [.. LastOfInterval(points, interval).Select(point => point with { Time = Floor(point.Time, interval) })];
    }

    /// <summary>
    ///     The window of the newest <paramref name="limit" /> (1 to 1000) intervals before <paramref name="before" />: it ends
    ///     at the boundary of the interval not later than <paramref name="before" />.
    /// </summary>
    public static (DateTimeOffset From, DateTimeOffset To) Window(TimeSpan interval, DateTimeOffset before, int limit)
    {
        DateTimeOffset to = Floor(before, interval);
        return (to - (interval * Math.Clamp(limit, 1, MaxLimit)), to);
    }

    /// <summary>
    ///     The name of an interval in the requests of the service: <c>1m</c>, <c>5m</c>, <c>15m</c>, <c>1h</c>, <c>4h</c>,
    ///     <c>1d</c>.
    /// </summary>
    public static string Interval(TimeSpan interval)
    {
        return interval == TimeSpan.FromMinutes(1) ? "1m" : Timeframes.Name(interval);
    }

    // The pages of the window, each from where the one before said to read on.
    private async Task<RecentRead<T>> Read<T>(string path, string property, DateTimeOffset from, DateTimeOffset to, Func<JsonElement, T> item, CancellationToken cancellation, Action<JsonElement>? answer = null)
    {
        List<T> items = [];
        DateTimeOffset start = from;
        while (true)
        {
            string request = $"{path}{(path.Contains('?') ? '&' : '?')}from={Stamp(start)}&to={Stamp(to)}";
            (bool loading, DateTimeOffset? next) = await Page(request, property, items, item, cancellation, answer);
            if (loading)
            {
                return RecentRead<T>.StillLoading;
            }

            if (next is not { } continueFrom || continueFrom >= to || continueFrom <= start)
            {
                return new RecentRead<T>(Loading: false, items);
            }

            start = continueFrom;
        }
    }

    private async Task<(bool Loading, DateTimeOffset? ContinueFrom)> Page<T>(string request, string property, List<T> items, Func<JsonElement, T> item, CancellationToken cancellation, Action<JsonElement>? answer)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.GetAsync(request, cancellation);
        }
        catch (HttpRequestException exception)
        {
            throw new HistoryUnavailableException("The REST of the market-data service did not answer.", exception);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                return (true, null);
            }

            if (!response.IsSuccessStatusCode)
            {
                // The message names what was asked, not the pair: the scanner tells one reason once for all pairs.
                string body = await response.Content.ReadAsStringAsync(cancellation);
                string what = request[..request.IndexOf('?')].Split('/')[^1];
                string reason = $"The REST of the market-data service answered {(int)response.StatusCode} to {what}";
                throw new HistoryUnavailableException($"{reason}: {(body.Length > 200 ? body[..200] : body)}", reason: reason);
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation));
            JsonElement root = document.RootElement;
            if (root.TryGetProperty("loading", out JsonElement loading) && loading.ValueKind == JsonValueKind.True)
            {
                return (true, null);
            }

            items.AddRange(root.GetProperty(property).EnumerateArray().Select(item));
            answer?.Invoke(root);
            return (false, root.TryGetProperty("continueFrom", out JsonElement next) && next.ValueKind == JsonValueKind.String ? Moment(next.GetString()!) : null);
        }
    }

    private static DateTimeOffset Floor(DateTimeOffset moment, TimeSpan interval)
    {
        return new DateTimeOffset(moment.UtcTicks - (moment.UtcTicks % interval.Ticks), TimeSpan.Zero);
    }

    private static string Stamp(DateTimeOffset moment)
    {
        return Uri.EscapeDataString(moment.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
    }

    private static DateTimeOffset Time(JsonElement item, string name)
    {
        return Moment(item.GetProperty(name).GetString()!);
    }

    private static DateTimeOffset Moment(string text)
    {
        return DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
    }

    // A number as the decimal text the service wrote: a JSON number as it stands, a string as it is, null as nothing.
    private static string? Number(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.String => value.GetString(),
            _ => null
        };
    }
}
