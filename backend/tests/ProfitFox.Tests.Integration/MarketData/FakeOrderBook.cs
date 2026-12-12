using System.Globalization;

using Microsoft.AspNetCore.Http;

namespace ProfitFox.Tests.Integration.MarketData;

/// <summary>
///     A wall the fake market-data service keeps (change add-pair-order-book, task 1.3), as its history tells it: the side
///     <c>bid</c> or <c>ask</c>, the sizes in coins, <see cref="End" /> null while it stands, or <c>filled</c>,
///     <c>cancelled</c>, <c>outOfView</c>, <c>lost</c>.
/// </summary>
public sealed record FakeWall(
    string Side,
    decimal Price,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt = null,
    string? End = null,
    decimal Placed = 1000m,
    decimal? Remaining = null,
    decimal Filled = 0m,
    decimal Cancelled = 0m,
    int Fills = 0);

/// <summary>
///     A minute of the book the fake market-data service keeps (change add-pair-order-book, task 5.1): its samples, spread,
///     slippages and reaches, and the depth of its bands by percent, the bids and the asks.
/// </summary>
public sealed record FakeBookMinute(
    DateTimeOffset Time,
    int Samples = 60,
    decimal? Spread = 0.0001m,
    decimal? BuySlippage = null,
    decimal? SellSlippage = null,
    decimal? BidReach = null,
    decimal? AskReach = null,
    IReadOnlyDictionary<decimal, (decimal? Bid, decimal? Ask)>? Bands = null);

/// <summary>
///     A column of the map of the book the fake market-data service keeps (change add-pair-order-book, task 7.1).
/// </summary>
public sealed record FakeMapColumn(DateTimeOffset Time, string Interval, int BidFrom, long[] Bids, int AskFrom, long[] Asks, int Samples = 12);

/// <summary>
///     The reads of the order book of the fake market-data service, as the real one answers them since its change
///     add-order-book (live contract checked on 2026-12-12, change add-pair-order-book, task 1.3): the book now from
///     <see cref="FakeMarketData.OrderBooks" /> as it is written there, the history of walls from
///     <see cref="FakeMarketData.Walls" /> — the walls that stood in <c>[from, to)</c>, latest start first, after
///     <c>minTurnover</c> (placed times price) and <c>minSeconds</c> (an open wall counted to now), at most
///     <see cref="FakeMarketData.WallsPerPage" /> and <c>next</c> the cursor of the rest. An instrument the service does not
///     collect answers with the empty book, as the real one does.
/// </summary>
public static class FakeOrderBook
{
    /// <summary>
    ///     The book of an instrument that is not collected, as the service writes it.
    /// </summary>
    public const string None =
        """
        { "time": null, "bid": null, "ask": null, "spread": null, "buySlippage": null, "sellSlippage": null, "bidReach": null, "askReach": null, "bands": [], "wallThreshold": null, "walls": [] }
        """;

    public static async Task<IResult> Now(FakeMarketData data, HttpRequest request, string id)
    {
        Record(data, request, $"order-book {id}");
        if (data.OrderBookHang)
        {
            await Task.Delay(Timeout.Infinite, request.HttpContext.RequestAborted);
        }

        if (data.OrderBookFailure is { } failure)
        {
            return Results.Problem("the fake service failed", statusCode: failure);
        }

        return Results.Text(data.OrderBooks.TryGetValue(id, out string? book) ? book : None, "application/json");
    }

    public static IResult Walls(FakeMarketData data, HttpRequest request, string id)
    {
        Record(data, request, $"order-book/walls {id}");
        if (data.OrderBookFailure is { } failure)
        {
            return Results.Problem("the fake service failed", statusCode: failure);
        }

        if (Moment(request.Query["from"]) is not { } from || Moment(request.Query["to"]) is not { } to || from >= to)
        {
            return Results.Json(new { error = "from and to are required, from before to" }, statusCode: StatusCodes.Status400BadRequest);
        }

        decimal minTurnover = decimal.TryParse(request.Query["minTurnover"], NumberStyles.Float, CultureInfo.InvariantCulture, out decimal turnover) ? turnover : 0m;
        int minSeconds = int.TryParse(request.Query["minSeconds"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int seconds) ? seconds : 0;
        int skip = request.Query["cursor"].ToString() is { Length: > 0 } cursor ? int.Parse(cursor[2..], CultureInfo.InvariantCulture) : 0;
        DateTimeOffset now = data.Time.GetUtcNow();
        List<FakeWall> walls =
        [
            .. (data.Walls.TryGetValue(id, out List<FakeWall>? kept) ? kept : [])
                .Where(wall => wall.StartedAt < to && (wall.EndedAt is null || wall.EndedAt >= from))
                .Where(wall => wall.Placed * wall.Price >= minTurnover)
                .Where(wall => ((wall.EndedAt ?? now) - wall.StartedAt).TotalSeconds >= minSeconds)
                .OrderByDescending(wall => wall.StartedAt)
        ];
        List<FakeWall> page = [.. walls.Skip(skip).Take(data.WallsPerPage)];
        return Results.Json(new
        {
            walls = page.Select(wall => new
            {
                side = wall.Side,
                price = wall.Price,
                startedAt = Text(wall.StartedAt),
                endedAt = wall.EndedAt is { } ended ? Text(ended) : null,
                end = wall.End,
                placed = wall.Placed,
                remaining = wall.Remaining ?? (wall.EndedAt is null ? wall.Placed - wall.Filled - wall.Cancelled : 0m),
                filled = wall.Filled,
                cancelled = wall.Cancelled,
                fills = wall.Fills
            }),
            next = skip + page.Count < walls.Count ? $"c:{skip + page.Count}" : null
        });
    }

    /// <summary>
    ///     The minutes of the book of <c>[from, to)</c>, or with <c>interval</c> one row an interval with a minute, its values
    ///     the means of its minutes weighted by their samples; at most 1000 rows and <c>continueFrom</c> the start of the
    ///     first left out, as the service answers.
    /// </summary>
    public static IResult Minutes(FakeMarketData data, HttpRequest request, string id)
    {
        string? interval = request.Query["interval"];
        Record(data, request, $"order-book/minutes {id} {interval}");
        if (data.OrderBookFailure is { } failure)
        {
            return Results.Problem("the fake service failed", statusCode: failure);
        }

        TimeSpan step = interval switch
        {
            null or "" => TimeSpan.FromMinutes(1),
            "5m" => TimeSpan.FromMinutes(5),
            "15m" => TimeSpan.FromMinutes(15),
            "1h" => TimeSpan.FromHours(1),
            "4h" => TimeSpan.FromHours(4),
            "1d" => TimeSpan.FromDays(1),
            _ => TimeSpan.Zero
        };
        if (step == TimeSpan.Zero || Moment(request.Query["from"]) is not { } from || Moment(request.Query["to"]) is not { } to || from >= to)
        {
            return Results.Json(new { error = "a known interval, from and to are required" }, statusCode: StatusCodes.Status400BadRequest);
        }

        List<IGrouping<DateTimeOffset, FakeBookMinute>> rows =
        [
            .. (data.BookMinutes.TryGetValue(id, out List<FakeBookMinute>? minutes) ? minutes : [])
                .Where(minute => minute.Time >= from && minute.Time < to)
                .GroupBy(minute => new DateTimeOffset(minute.Time.UtcTicks - (minute.Time.UtcTicks % step.Ticks), TimeSpan.Zero))
                .OrderBy(row => row.Key)
        ];
        decimal? Mean(IGrouping<DateTimeOffset, FakeBookMinute> row, Func<FakeBookMinute, decimal?> value)
        {
            List<FakeBookMinute> told = [.. row.Where(minute => value(minute) is not null)];
            int samples = told.Sum(minute => minute.Samples);
            return samples == 0 ? null : told.Sum(minute => value(minute)!.Value * minute.Samples) / samples;
        }

        decimal[] percents = [0.25m, 0.5m, 1m, 2m, 5m];
        return Results.Json(new
        {
            minutes = rows.Take(1000).Select(row => new
            {
                time = Text(row.Key),
                samples = row.Sum(minute => minute.Samples),
                spread = Mean(row, minute => minute.Spread),
                buySlippage = Mean(row, minute => minute.BuySlippage),
                sellSlippage = Mean(row, minute => minute.SellSlippage),
                bidReach = Mean(row, minute => minute.BidReach),
                askReach = Mean(row, minute => minute.AskReach),
                bands = percents.Select(percent => new
                {
                    percent,
                    bid = Mean(row, minute => minute.Bands?.GetValueOrDefault(percent).Bid),
                    ask = Mean(row, minute => minute.Bands?.GetValueOrDefault(percent).Ask)
                })
            }),
            continueFrom = rows.Count > 1000 ? Text(rows[1000].Key) : null
        });
    }

    /// <summary>
    ///     The columns of the map of an interval in <c>[from, to)</c>, at most <see cref="FakeMarketData.MapPerPage" /> and
    ///     <c>continueFrom</c> the start of the first left out, as the service answers.
    /// </summary>
    public static IResult Map(FakeMarketData data, HttpRequest request, string id)
    {
        string interval = request.Query["interval"].ToString();
        Record(data, request, $"order-book/map {id} {interval}");
        if (data.OrderBookFailure is { } failure)
        {
            return Results.Problem("the fake service failed", statusCode: failure);
        }

        if (interval is not ("5m" or "15m" or "1h" or "4h" or "1d") || Moment(request.Query["from"]) is not { } from || Moment(request.Query["to"]) is not { } to || from >= to)
        {
            return Results.Json(new { error = "an interval, from and to are required" }, statusCode: StatusCodes.Status400BadRequest);
        }

        List<FakeMapColumn> columns =
        [
            .. (data.MapColumns.TryGetValue(id, out List<FakeMapColumn>? kept) ? kept : [])
                .Where(column => column.Interval == interval && column.Time >= from && column.Time < to)
                .OrderBy(column => column.Time)
        ];
        return Results.Json(new
        {
            step = 0.001m,
            columns = columns.Take(data.MapPerPage).Select(column => new
            {
                time = Text(column.Time),
                samples = column.Samples,
                bidFrom = column.BidFrom,
                bids = column.Bids,
                askFrom = column.AskFrom,
                asks = column.Asks
            }),
            continueFrom = columns.Count > data.MapPerPage ? Text(columns[data.MapPerPage].Time) : null
        });
    }

    private static void Record(FakeMarketData data, HttpRequest request, string name)
    {
        lock (data.RestRequests)
        {
            data.RestRequests.Add(name);
            data.RestQueries.Add($"{request.Path}{request.QueryString}");
        }
    }

    private static DateTimeOffset? Moment(string? text)
    {
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset moment) ? moment : null;
    }

    private static string Text(DateTimeOffset moment)
    {
        return moment.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss+00:00", CultureInfo.InvariantCulture);
    }
}
