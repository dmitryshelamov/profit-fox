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
