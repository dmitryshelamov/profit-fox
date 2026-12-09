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
///     «Таблица выплат»): the payments are read back from now in windows of 30 days until the page and one payment after it
///     are held, or a window has none — the start of the history. The answer of a page is kept 60 seconds (design.md,
///     decision 6), one that loads or failed 5.
/// </summary>
internal sealed class GetPairFundingPaymentsQueryHandler(ChartPairs pairs, IRecentHistory history, TimeProvider time, AnswerMemory memory, PageReads? reads = null)
    : IRequestHandler<GetPairFundingPaymentsQuery, PairFundingPaymentsInternal?>
{
    private const int PageSize = GetPairFundingPaymentsQuery.PageSize;

    // The window of one read back.
    private static readonly TimeSpan Span = TimeSpan.FromDays(30);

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

        return await memory.Get($"funding-payments:{pair.Id}:{page}", GetPairFundingQueryHandler.Keep, () => Read(pair, request.Symbol, page), answer => answer.Loading, cancellationToken);
    }

    private async Task<PairFundingPaymentsInternal> Read(Instrument pair, string symbol, int page)
    {
        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset end = new DateTimeOffset(now.UtcTicks - (now.UtcTicks % TimeSpan.TicksPerSecond), TimeSpan.Zero) + TimeSpan.FromSeconds(1);
        int wanted = (page * PageSize) + 1;
        List<HistoryPayment> payments = [];
        try
        {
            IReadSteps steps = (reads ?? new PageReads(time)).Of(symbol);
            while (payments.Count < wanted)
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

                payments.AddRange(read.Items.OrderByDescending(payment => payment.Time));
                end = start;
            }
        }
        catch (ReadTimedOutException)
        {
            return new PairFundingPaymentsInternal(Loading: true, page, [], HasMore: false);
        }

        IReadOnlyList<FundingRatePoint> items =
        [
            .. payments
                .Skip((page - 1) * PageSize)
                .Take(PageSize)
                .Select(payment => new FundingRatePoint(payment.Time, decimal.Parse(payment.Rate, NumberStyles.Float, CultureInfo.InvariantCulture)))
        ];
        return new PairFundingPaymentsInternal(Loading: false, page, items, HasMore: payments.Count > page * PageSize);
    }
}
