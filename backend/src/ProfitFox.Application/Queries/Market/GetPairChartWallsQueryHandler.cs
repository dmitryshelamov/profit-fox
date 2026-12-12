using System.Globalization;

using MediatR;

using ProfitFox.Application.Contracts.Preview;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.Services.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The walls of a page of the chart (change add-pair-order-book, design.md, decision 7; spec pair-indicators «Стены
///     стакана на графике»): the walls of the history that stood in the window of the page of candles — the
///     <see cref="GetPairChartQueryHandler.Page" /> closed candles before its end — read with the least length of half a
///     candle and 5 minutes, the floor of the history of the service; of them the ended ones and the open ones not smaller
///     than the threshold of the pair, and on the first page the open walls of the book now not smaller than it too — the
///     younger than 5 minutes come only from there. A wall told by both is one. Each wall stands from the candle it started
///     in to the candle it ended in, an open one to the right edge; the 300 largest of the page are given. The answer is
///     kept 15 seconds; a failure of the service is that of the request.
/// </summary>
internal sealed class GetPairChartWallsQueryHandler(ChartPairs pairs, PairBookReads reads, TimeProvider time, AnswerMemory memory)
    : IRequestHandler<GetPairChartWallsQuery, PairChartWallsInternal?>
{
    /// <summary>
    ///     The most walls a page of the chart draws (spec «Стены стакана на графике»).
    /// </summary>
    public const int Most = 300;

    /// <summary>
    ///     The floor of the history of the service: it keeps the walls that stood 5 minutes or longer.
    /// </summary>
    public static readonly TimeSpan Floor = TimeSpan.FromMinutes(5);

    // The walls of the history a page reads at most before it takes the largest.
    private const int ReadMost = 5000;

    /// <exception cref="IdeasRequestException">The timeframe is not one of the five.</exception>
    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public async Task<PairChartWallsInternal?> Handle(GetPairChartWallsQuery request, CancellationToken cancellationToken)
    {
        if (!Timeframes.TryParse(request.Timeframe, out TimeSpan timeframe))
        {
            throw new IdeasRequestException([new PreviewErrorInternal("InvalidTimeframe", $"таймфрейм — один из {Timeframes.Listed}") { Field = "timeframe" }]);
        }

        if (await pairs.Find(request.Symbol, cancellationToken) is not { } pair)
        {
            return null;
        }

        if (pair.Exchange == Exchange.TInvest)
        {
            return new PairChartWallsInternal(timeframe, null, []);
        }

        string end = request.Before is { } before ? before.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) : "now";
        return await memory.Get(
            $"walls-chart:{pair.Id}:{timeframe.Ticks}:{end}",
            PairBookReads.WallsKeep,
            () => Read(pair.Id, request.Symbol, timeframe, request.Before),
            brief: null,
            cancellationToken);
    }

    private async Task<PairChartWallsInternal> Read(string instrumentId, string symbol, TimeSpan timeframe, DateTimeOffset? before)
    {
        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset end = Floored(before ?? now, timeframe);
        DateTimeOffset from = end - (timeframe * GetPairChartQueryHandler.Page);
        DateTimeOffset to = before is null ? Floored(now, TimeSpan.FromSeconds(1)) + TimeSpan.FromSeconds(1) : end;
        int minSeconds = (int)Math.Max(timeframe.TotalSeconds / 2, Floor.TotalSeconds);
        OrderBookNow book = await reads.Now(instrumentId, symbol, CancellationToken.None);
        decimal? threshold = book.WallThreshold;
        (IReadOnlyList<BookWall> history, _) = await reads.Walls(instrumentId, symbol, from, to, null, minSeconds, ReadMost, CancellationToken.None);
        IEnumerable<BookWall> open = before is null ? book.Walls.Where(wall => wall.End is null) : [];
        Dictionary<(BookSide, decimal, DateTimeOffset), BookWall> walls = [];
        foreach (BookWall wall in history.Concat(open))
        {
            if (wall.End is null && (threshold is not { } least || OrderBookTabs.Size(wall) < least))
            {
                continue;
            }

            // The book now is the later word on an open wall.
            walls[(wall.Side, wall.Price, wall.StartedAt)] = wall;
        }

        DateTimeOffset at = book.Time ?? now;
        IReadOnlyList<ChartWallInternal> drawn =
        [
            .. walls.Values
                .Select(wall => OrderBookTabs.Row(wall, book.Mid, at))
                .OrderByDescending(row => row.Size)
                .Take(Most)
                .Select(row => new ChartWallInternal(Floored(row.Wall.StartedAt, timeframe), row.Wall.EndedAt is { } ended ? Floored(ended, timeframe) : null, row))
        ];
        return new PairChartWallsInternal(timeframe, threshold, drawn);
    }

    private static DateTimeOffset Floored(DateTimeOffset moment, TimeSpan interval)
    {
        return new DateTimeOffset(moment.UtcTicks - (moment.UtcTicks % interval.Ticks), TimeSpan.Zero);
    }
}
