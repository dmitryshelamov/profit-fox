using System.Globalization;

using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     A page of the funding payments of a pair, the newest first (change redesign-pair-page, spec pair-funding-costs
///     «Таблица выплат», «Колонки таблицы выплат»; design.md, decision 13): the payments are read back from now in windows of
///     30 days until the page, one payment after it and the 7 days before its oldest row are held, or a window has none — the
///     start of the history. The hourly candles from the oldest row to the newest are read at once for the prices; a payment
///     of the hour not closed yet takes the open of the first minute of its hour. The answer of a page is kept 60 seconds
///     (design.md, decision 6), one that loads or failed 5.
/// </summary>
internal sealed class GetPairFundingPaymentsQueryHandler(ChartPairs pairs, IRecentHistory history, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairFundingPaymentsQuery, PairFundingPaymentsInternal?>
{
    private const int PageSize = GetPairFundingPaymentsQuery.PageSize;

    // The window of one read back.
    private static readonly TimeSpan Span = TimeSpan.FromDays(30);

    // The days of the sum of a row.
    private static readonly TimeSpan Week = TimeSpan.FromDays(7);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public async Task<PairFundingPaymentsInternal?> Handle(GetPairFundingPaymentsQuery request, CancellationToken cancellationToken)
    {
        if (await pairs.Find(request.Symbol, cancellationToken) is not { } pair)
        {
            return null;
        }

        int page = Math.Max(1, request.Page);
        if (pair.Exchange == Exchange.TInvest)
        {
            return new PairFundingPaymentsInternal(Loading: false, page, [], HasMore: false);
        }

        return await memory.Get($"funding-payments:{pair.Id}:{page}", GetPairFundingQueryHandler.Keep, () => Read(pair, request.Symbol, page), answer => answer.Loading || answer.Partial, cancellationToken);
    }

    private async Task<PairFundingPaymentsInternal> Read(Instrument pair, string symbol, int page)
    {
        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset end = new DateTimeOffset(now.UtcTicks - (now.UtcTicks % TimeSpan.TicksPerSecond), TimeSpan.Zero) + TimeSpan.FromSeconds(1);
        int wanted = (page * PageSize) + 1;
        // Newest first.
        List<(DateTimeOffset Time, decimal Rate)> payments = [];
        IReadSteps steps = (reads ?? new PageReads(time)).Of(symbol);
        try
        {
            while (payments.Count < wanted || Short(payments, page))
            {
                DateTimeOffset start = end - Span;
                DateTimeOffset until = end;
                RecentRead<HistoryPayment> read = await steps.Run("funding-payments", token => history.Funding(pair.Id, start, until, token), CancellationToken.None);
                if (read.Loading)
                {
                    return new PairFundingPaymentsInternal(Loading: true, page, [], HasMore: false);
                }

                if (read.Items.Count == 0)
                {
                    break;
                }

                payments.AddRange(read.Items.OrderByDescending(payment => payment.Time).Select(payment => (payment.Time, decimal.Parse(payment.Rate, NumberStyles.Float, CultureInfo.InvariantCulture))));
                end = start;
            }

            int first = (page - 1) * PageSize;
            int count = Math.Clamp(payments.Count - first, 0, PageSize);
            if (count == 0)
            {
                return new PairFundingPaymentsInternal(Loading: false, page, [], HasMore: false);
            }

            // The candles of the prices are a helper read (review of group 11): failing or loading they leave dashes in «Цена».
            Dictionary<DateTimeOffset, decimal>? prices = await Prices(pair, steps, payments[first + count - 1].Time, payments[first].Time, now);
            IReadOnlyList<FundingPaymentRowInternal> items = [.. Enumerable.Range(first, count).Select(index => Row(payments, index, prices ?? []))];
            return new PairFundingPaymentsInternal(Loading: false, page, items, HasMore: payments.Count > page * PageSize) { Partial = prices is null };
        }
        catch (ReadTimedOutException)
        {
            return new PairFundingPaymentsInternal(Loading: true, page, [], HasMore: false);
        }
    }

    // Whether the payments read do not reach 7 days before the oldest row of the page yet.
    private static bool Short(List<(DateTimeOffset Time, decimal Rate)> payments, int page)
    {
        int oldest = Math.Min(page * PageSize, payments.Count) - 1;
        return oldest >= 0 && payments[^1].Time > payments[oldest].Time - Week;
    }

    // The row of the payment at `index` of the payments newest first.
    private static FundingPaymentRowInternal Row(List<(DateTimeOffset Time, decimal Rate)> payments, int index, Dictionary<DateTimeOffset, decimal> prices)
    {
        (DateTimeOffset moment, decimal rate) = payments[index];
        // The step to the payment before; the oldest payment known takes that of the next one.
        TimeSpan? step = index + 1 < payments.Count ? moment - payments[index + 1].Time : index > 0 ? payments[index - 1].Time - moment : null;
        decimal? annual = step is { } between && between > TimeSpan.Zero ? rate * 8760m / (decimal)between.TotalHours : null;
        decimal accumulated = 0;
        for (int older = index; older < payments.Count && payments[older].Time > moment - Week; older++)
        {
            accumulated += payments[older].Rate;
        }

        return new FundingPaymentRowInternal(moment, rate, annual, accumulated, prices.TryGetValue(Floor(moment, Hour), out decimal price) ? price : null);
    }

    // The opens of the hourly candles from the hour of the oldest payment to that of the newest, by the hour; the hour not
    // closed yet by its first minute, one candle read once it closed. Null while the service loads them, or when it failed.
    private async Task<Dictionary<DateTimeOffset, decimal>?> Prices(Instrument pair, IReadSteps steps, DateTimeOffset oldest, DateTimeOffset newest, DateTimeOffset now)
    {
        try
        {
            return await ReadPrices(pair, steps, oldest, newest, now);
        }
        catch (Exception exception) when (exception is ReadTimedOutException or HistoryUnavailableException)
        {
            return null;
        }
    }

    private async Task<Dictionary<DateTimeOffset, decimal>?> ReadPrices(Instrument pair, IReadSteps steps, DateTimeOffset oldest, DateTimeOffset newest, DateTimeOffset now)
    {
        DateTimeOffset current = Floor(now, Hour);
        DateTimeOffset newestHour = Floor(newest, Hour);
        DateTimeOffset before = newestHour < current ? newestHour + Hour : current;
        int hours = (int)((before - Floor(oldest, Hour)).Ticks / Hour.Ticks);
        Dictionary<DateTimeOffset, decimal> prices = [];
        if (hours > 0)
        {
            RecentRead<HistoryCandle> candles = await steps.Run("funding-payments-candles", token => history.Candles(pair.Id, Hour, before, hours, token), CancellationToken.None);
            if (candles.Loading)
            {
                return null;
            }

            foreach (HistoryCandle candle in candles.Items)
            {
                prices[candle.OpenTime] = Parse(candle.Open);
            }
        }

        if (newestHour >= current && now >= current + Minute)
        {
            RecentRead<HistoryCandle> first = await steps.Run("funding-payments-minutes", token => history.Candles(pair.Id, Minute, current + Minute, 1, token), CancellationToken.None);
            if (first.Loading)
            {
                return null;
            }

            if (first.Items.FirstOrDefault(candle => candle.OpenTime == current) is { } minute)
            {
                prices[current] = Parse(minute.Open);
            }
        }

        return prices;
    }

    private static decimal Parse(string text)
    {
        return decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    private static DateTimeOffset Floor(DateTimeOffset moment, TimeSpan interval)
    {
        return new DateTimeOffset(moment.UtcTicks - (moment.UtcTicks % interval.Ticks), TimeSpan.Zero);
    }
}
