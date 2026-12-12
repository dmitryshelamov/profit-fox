using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.Services.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The order book of a pair (change add-pair-order-book, design.md, decisions 3 and 4; spec pair-order-book «Источник
///     книги», «Стакан в ответе API»): the book now from the market-data service, kept 3 seconds for every page of the pair,
///     and the tab counted from it for the step asked; the counts of the hour from the walls of its history that stood in the
///     last hour, not smaller than the step — a failure of that read leaves them empty, not the book. A share of MOEX has no
///     book.
/// </summary>
internal sealed class GetPairOrderBookQueryHandler(ChartPairs pairs, PairBookReads reads)
    : IRequestHandler<GetPairOrderBookQuery, PairOrderBookInternal?>
{
    // The walls of the hour a read holds at most: more than enough for the counts of an hour.
    private const int HourMost = 1000;

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public async Task<PairOrderBookInternal?> Handle(GetPairOrderBookQuery request, CancellationToken cancellationToken)
    {
        if (await pairs.Find(request.Symbol, cancellationToken) is not { } pair || pair.Exchange == Exchange.TInvest)
        {
            return null;
        }

        OrderBookNow now = await reads.Now(pair.Id, request.Symbol, cancellationToken);
        IReadOnlyList<BookWall>? lastHour = null;
        if (now.Time is { } time && OrderBookTabs.MinSize(now.WallThreshold, request.Step) is { } minSize)
        {
            try
            {
                // One window for the 15 seconds its read is kept (second review, finding D), reaching a step before the hour.
                DateTimeOffset end = PairBookReads.WindowEnd(time);
                (lastHour, _) = await reads.Walls(pair.Id, request.Symbol, end - Hour - PairBookReads.WallsKeep, end, minSize, HourMost, cancellationToken);
            }
            catch (HistoryUnavailableException)
            {
                lastHour = null;
            }
        }

        return new PairOrderBookInternal(now, OrderBookTabs.Of(now, request.Step, lastHour));
    }
}
