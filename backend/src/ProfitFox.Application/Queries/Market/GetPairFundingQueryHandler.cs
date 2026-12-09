using System.Globalization;

using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The funding of a pair for its tab «Фандинг» (change redesign-pair-page, spec pair-funding-costs): the payments of the
///     last year and a day, read at once; a period holds those later than its start and not later than now, and a pair whose
///     first payment is later than the start of a period tells the whole days its history covers. The step is the time
///     between the last two payments; the next payment and its rate are those of the snapshot of the pair, as in the header,
///     the next payment counted as the first step after now when the snapshot has none after now; the rate of a year is that
///     of 30 days times 365 / 30 when the first payment was 30 days ago or earlier.
///     The answer is kept 60 seconds (design.md, decision 6), one that loads or failed 5.
/// </summary>
internal sealed class GetPairFundingQueryHandler(ChartPairs pairs, IRecentHistory history, IMarketPairRepository snapshots, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairFundingQuery, PairFundingInternal?>
{
    /// <summary>
    ///     How long the answer of a pair is kept (design.md, decision 6).
    /// </summary>
    public static readonly TimeSpan Keep = TimeSpan.FromSeconds(60);

    /// <summary>
    ///     The periods of the sums, in days (spec «Суммы выплат за периоды»).
    /// </summary>
    public static readonly IReadOnlyList<int> Periods = [1, 7, 30, 365];

    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public async Task<PairFundingInternal?> Handle(GetPairFundingQuery request, CancellationToken cancellationToken)
    {
        if (await pairs.Find(request.Symbol, cancellationToken) is not { } pair)
        {
            return null;
        }

        // A share of MOEX has no funding: nothing is asked of the service.
        if (pair.Exchange == Exchange.TInvest)
        {
            return new PairFundingInternal(Loading: false, null, null, null, [], null);
        }

        return await memory.Get($"funding:{pair.Id}", Keep, () => Read(pair, request.Symbol), answer => answer.Loading, cancellationToken);
    }

    private async Task<PairFundingInternal> Read(Instrument pair, string symbol)
    {
        DateTimeOffset now = time.GetUtcNow();
        // A payment of now is in the periods: the window of the service ends after it, on a whole second.
        DateTimeOffset to = Floor(now, TimeSpan.FromSeconds(1)) + TimeSpan.FromSeconds(1);
        RecentRead<HistoryPayment> read;
        try
        {
            IReadSteps steps = (reads ?? new PageReads(time)).Of(symbol);
            read = await steps.Run("funding-payments", token => history.Funding(pair.Id, now.AddDays(-(Periods[^1] + 1)), to, token), CancellationToken.None);
        }
        catch (ReadTimedOutException)
        {
            read = RecentRead<HistoryPayment>.StillLoading;
        }

        if (read.Loading)
        {
            return new PairFundingInternal(Loading: true, null, null, null, [], null);
        }

        List<(DateTimeOffset Time, decimal Rate)> payments = [.. read.Items.Where(payment => payment.Time <= now).Select(payment => (payment.Time, Rate(payment.Rate))).OrderBy(payment => payment.Time)];
        DateTimeOffset? first = payments.Count > 0 ? payments[0].Time : null;
        IReadOnlyList<FundingPeriodInternal> periods =
        [
            .. Periods.Select(days =>
            {
                DateTimeOffset start = now.AddDays(-days);
                List<decimal> rates = [.. payments.Where(payment => payment.Time > start).Select(payment => payment.Rate)];
                // Whole days the history reaches, rounded down (review of group 7): 29 days and 13 hours are 29.
                int covered = first is { } since && since > start ? (int)Math.Floor((now - since).TotalDays) : days;
                return new FundingPeriodInternal(days, rates.Sum(), rates.Count, first is null ? 0 : covered);
            })
        ];
        // The rate of a year needs the first payment 30 days ago or earlier (spec «Годовая ставка»).
        decimal? annual = first is { } oldest && oldest <= now.AddDays(-30) ? periods[2].Sum * 365 / 30 : null;
        (TimeSpan? step, DateTimeOffset? counted) = Next(payments, now);
        MarketPair? snapshot = (await snapshots.FindAsync(symbol, CancellationToken.None))?.Pair;
        // The next payment is that of the snapshot, the time the header shows (review of group 7; the scanner counts it from
        // the payments, design.md, decision 4); counted from the payments when the snapshot has none after now.
        DateTimeOffset? next = snapshot?.NextFunding is { } told && told > now ? told : counted;
        return new PairFundingInternal(Loading: false, snapshot?.FundingRate, next, step, periods, annual) { Recent = Recent(payments, now) };
    }

    // The payments of the last 30 days, oldest first, each with the sum of the rates of the 7 days up to it (spec «График
    // выплат»; design.md, decision 13): the payments of the year read hold the 7 days before the oldest of them.
    private static IReadOnlyList<FundingRecentInternal> Recent(List<(DateTimeOffset Time, decimal Rate)> payments, DateTimeOffset now)
    {
        DateTimeOffset start = now.AddDays(-30);
        List<FundingRecentInternal> recent = [];
        int from = 0;
        decimal sum = 0;
        for (int index = 0; index < payments.Count; index++)
        {
            sum += payments[index].Rate;
            while (payments[from].Time <= payments[index].Time.AddDays(-7))
            {
                sum -= payments[from].Rate;
                from++;
            }

            if (payments[index].Time > start)
            {
                recent.Add(new FundingRecentInternal(payments[index].Time, payments[index].Rate, sum));
            }
        }

        return recent;
    }

    // The step between the last two payments and the first step after now; none with fewer than two payments.
    private static (TimeSpan? Step, DateTimeOffset? Next) Next(List<(DateTimeOffset Time, decimal Rate)> payments, DateTimeOffset now)
    {
        if (payments.Count < 2 || payments[^1].Time <= payments[^2].Time)
        {
            return (null, null);
        }

        TimeSpan step = payments[^1].Time - payments[^2].Time;
        DateTimeOffset next = payments[^1].Time + step;
        while (next <= now)
        {
            next += step;
        }

        return (step, next);
    }

    private static decimal Rate(string text)
    {
        return decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    private static DateTimeOffset Floor(DateTimeOffset moment, TimeSpan interval)
    {
        return new DateTimeOffset(moment.UtcTicks - (moment.UtcTicks % interval.Ticks), TimeSpan.Zero);
    }
}
