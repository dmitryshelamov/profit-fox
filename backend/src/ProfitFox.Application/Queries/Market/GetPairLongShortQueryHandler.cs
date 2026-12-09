using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The long/short ratio of a pair (change redesign-pair-page, spec pair-long-short «Изменение доли лонгов в окне»): the
///     points of the last day and a quarter of an hour, the newest one, and the change of the share of longs in each of the
///     ten windows that end now — from the last point not later than the start of the window, or without one from the first
///     point not later than 15 minutes after it, to the newest point. Without a point at the start, or with a newest point
///     older than 15 minutes, the change is empty. The answer of a pair is kept 60 seconds (design.md, decision 6).
/// </summary>
internal sealed class GetPairLongShortQueryHandler(ChartPairs pairs, IRecentHistory history, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairLongShortQuery, PairLongShortInternal?>
{
    /// <summary>
    ///     How long the answer of a pair is kept.
    /// </summary>
    public static readonly TimeSpan Keep = TimeSpan.FromSeconds(60);

    /// <summary>
    ///     How old the newest point may be, and how late after the start of a window its first point.
    /// </summary>
    public static readonly TimeSpan Grace = WindowCover.Grace;

    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public async Task<PairLongShortInternal?> Handle(GetPairLongShortQuery request, CancellationToken cancellationToken)
    {
        if (await pairs.Find(request.Symbol, cancellationToken) is not { } pair)
        {
            return null;
        }

        // A share of MOEX has no ratio: nothing is asked of the service.
        if (pair.Exchange == Exchange.TInvest)
        {
            return new PairLongShortInternal(Loading: false, null, []);
        }

        return await memory.Get($"long-short:{pair.Id}", Keep, () => Read(pair, request.Symbol), answer => answer.Loading, cancellationToken);
    }

    private async Task<PairLongShortInternal> Read(Instrument pair, string symbol)
    {
        DateTimeOffset now = time.GetUtcNow();
        RecentRead<LongShortPoint> read;
        try
        {
            IReadSteps steps = (reads ?? new PageReads(time)).Of(symbol);
            read = await history.LongShortPoints(pair.Id, now - TimeSpan.FromMinutes(PairWindow.Lengths[^1]) - Grace, now, CancellationToken.None, steps);
        }
        catch (ReadTimedOutException)
        {
            read = RecentRead<LongShortPoint>.StillLoading;
        }

        List<LongShortPoint> points = [.. read.Items.OrderBy(point => point.Time)];
        LongShortPoint? newest = points.Count > 0 ? points[^1] : null;
        bool fresh = newest is not null && now - newest.Time <= Grace;
        return new PairLongShortInternal(
            read.Loading,
            newest,
            [.. PairWindow.Lengths.Select(minutes => new LongShortWindowInternal(minutes, fresh ? Change(points, newest!, now - TimeSpan.FromMinutes(minutes), TimeSpan.FromMinutes(minutes)) : null))]);
    }

    // The change of the share of longs from the point at the start of a window to the newest point, by the rule of the cover
    // of the windows of the open interest (design.md, decision 5): none without a point inside the window or with points that
    // cover less than half of it.
    private static decimal? Change(List<LongShortPoint> points, LongShortPoint newest, DateTimeOffset start, TimeSpan length)
    {
        LongShortPoint? first = WindowCover.StartPoint(start, points.LastOrDefault(point => point.Time <= start), points.FirstOrDefault(point => point.Time > start), point => point.Time);
        return first is not null && WindowCover.Covers(start, length, first.Time, newest.Time) ? newest.Long - first.Long : null;
    }
}
