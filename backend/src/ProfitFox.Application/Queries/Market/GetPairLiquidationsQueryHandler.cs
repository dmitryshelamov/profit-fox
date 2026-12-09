using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The liquidations of a pair (change redesign-pair-page, spec pair-liquidations «Ликвидации в окне», «Неполные минуты»,
///     «Вкладка «Ликвидации»»): the minutes of the last 24 hours with the current one, read at once; a window holds the
///     minutes opened later than its length before now, a window without one gives 0, and one with a minute heard not wholly
///     is incomplete; the twenty largest minutes of the day by the sum of longs and shorts. The answer of a pair is kept 10
///     seconds (design.md, decision 6), one that still loads or failed 5; a read out of the time of the page answers that the
///     liquidations load.
/// </summary>
internal sealed class GetPairLiquidationsQueryHandler(ChartPairs pairs, IRecentHistory history, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairLiquidationsQuery, PairLiquidationsInternal?>
{
    /// <summary>
    ///     How long the answer of a pair is kept (design.md, decision 6).
    /// </summary>
    public static readonly TimeSpan Keep = TimeSpan.FromSeconds(10);

    /// <summary>
    ///     How many of the largest minutes of the day the answer gives.
    /// </summary>
    public const int Largest = 20;

    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public async Task<PairLiquidationsInternal?> Handle(GetPairLiquidationsQuery request, CancellationToken cancellationToken)
    {
        if (await pairs.Find(request.Symbol, cancellationToken) is not { } pair)
        {
            return null;
        }

        // A share of MOEX has no liquidations: nothing is asked of the service.
        if (pair.Exchange == Exchange.TInvest)
        {
            return new PairLiquidationsInternal(Loading: false, [], []);
        }

        return await memory.Get($"liquidations:{pair.Id}", Keep, () => Read(pair, request.Symbol), answer => answer.Loading, cancellationToken);
    }

    private async Task<PairLiquidationsInternal> Read(Instrument pair, string symbol)
    {
        DateTimeOffset now = time.GetUtcNow();
        var day = TimeSpan.FromMinutes(PairWindow.Lengths[^1]);
        RecentRead<LiquidationSum> read;
        try
        {
            IReadSteps steps = (reads ?? new PageReads(time)).Of(symbol);
            read = await history.LiquidationMinutes(pair.Id, Floor(now - day, Minute), Floor(now, Minute) + Minute, CancellationToken.None, steps);
        }
        catch (ReadTimedOutException)
        {
            read = RecentRead<LiquidationSum>.StillLoading;
        }

        if (read.Loading)
        {
            return new PairLiquidationsInternal(Loading: true, [], []);
        }

        List<LiquidationSum> minutes = [.. read.Items.Where(minute => minute.Time > now - day)];
        IReadOnlyList<LiquidationWindowInternal> windows =
        [
            .. PairWindow.Lengths.Select(length =>
            {
                List<LiquidationSum> inside = [.. minutes.Where(minute => minute.Time > now - TimeSpan.FromMinutes(length))];
                return new LiquidationWindowInternal(length, inside.Sum(minute => minute.Longs.Turnover), inside.Sum(minute => minute.Shorts.Turnover), inside.Any(minute => !minute.Valid));
            })
        ];
        IReadOnlyList<LiquidationMinuteInternal> largest =
        [
            .. minutes
                .Where(minute => minute.Longs.Turnover + minute.Shorts.Turnover > 0)
                .OrderByDescending(minute => minute.Longs.Turnover + minute.Shorts.Turnover)
                .ThenBy(minute => minute.Time)
                .Take(Largest)
                .Select(minute => new LiquidationMinuteInternal(minute.Time, minute.Longs.Turnover, minute.Shorts.Turnover, minute.Longs.Count + minute.Shorts.Count, !minute.Valid))
        ];
        return new PairLiquidationsInternal(Loading: false, windows, largest);
    }

    private static DateTimeOffset Floor(DateTimeOffset moment, TimeSpan interval)
    {
        return new DateTimeOffset(moment.UtcTicks - (moment.UtcTicks % interval.Ticks), TimeSpan.Zero);
    }
}
