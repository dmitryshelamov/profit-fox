using System.Globalization;

using Microsoft.AspNetCore.Http;

namespace ProfitFox.Tests.Integration.MarketData;

/// <summary>
///     The REST of recent history of the fake market-data service, as the real service answers it (change
///     add-ideas-and-market, task 18.1):
///     <list type="bullet">
///         <item>
///             <c>GET api/instruments/{id}/candles?interval=&amp;from=&amp;to=</c> — both moments required, the window
///             <c>[from, to)</c> on the boundaries of the interval in UTC, at most 1000 candles, no <c>limit</c>; a
///             <c>to</c> in the future is allowed and gives the closed candles only. The answer
///             <c>{ "loading": false, "candles": [...], "covered": [...] }</c> carries the numbers as JSON numbers.
///         </item>
///         <item>
///             <c>GET api/instruments/{id}/funding-payments?from=&amp;to=</c> and <c>GET api/instruments/{id}/open-interest?from=&amp;to=</c>
///             — <c>{ "points": [...], "coveredFrom", "coveredUntil", "continueFrom" }</c>, at most 1000 points an answer,
///             <c>continueFrom</c> where to read on; the open interest is a point every 5 minutes, without <c>interval</c>.
///         </item>
///         <item>A pair of <see cref="FakeMarketData.Loading" /> is still loading: <c>202</c> with <c>"loading": true</c> and an empty list.</item>
///         <item>A request without <c>from</c> or <c>to</c>, with a window off the boundaries or with more than 1000 candles: <c>400</c>.</item>
///     </list>
///     The prices are those of the fake from <see cref="FakeMarketData.CoveredFrom" />, the current day included, the payments
///     those of <see cref="FakeMarketData.RateAt" />, the open interest 24 000 coins.
/// </summary>
internal static class FakeRecentHistory
{
    /// <summary>
    ///     The most candles or points one answer gives.
    /// </summary>
    public const int MaxItems = 1000;

    private static readonly TimeSpan InterestStep = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FundingStep = TimeSpan.FromHours(8);

    public static IResult Candles(FakeMarketData data, HttpRequest request, string id)
    {
        string? interval = request.Query["interval"];
        Record(data, request, $"candles {id} {interval}");
        if (Step(interval) is not { } step)
        {
            return BadRequest($"interval must be one of 1m, 5m, 15m, 1h, 4h, 1d, not '{interval}'");
        }

        if (Window(request) is not ({ } from, { } to))
        {
            return BadRequest("from and to are required");
        }

        if (from >= to)
        {
            return BadRequest("from must be before to");
        }

        if (Floor(from, step) != from || Floor(to, step) != to)
        {
            return BadRequest($"from and to must be on the boundaries of {interval}");
        }

        if ((to - from) / step > MaxItems)
        {
            return BadRequest($"at most {MaxItems} candles a request");
        }

        if (data.Loading.Contains(id))
        {
            return Results.Json(new { loading = true, candles = Array.Empty<object>(), covered = Array.Empty<object>() }, statusCode: StatusCodes.Status202Accepted);
        }

        // The service has synced up to the boundary of the interval not later than its clock less the lag of the instrument.
        DateTimeOffset now = data.Time.GetUtcNow() - data.CoveredLags.GetValueOrDefault(id, TimeSpan.Zero);
        decimal close = decimal.Parse(data.Closes.GetValueOrDefault(id, "100.25"), CultureInfo.InvariantCulture);
        List<object> candles = [];
        DateTimeOffset coveredFrom = data.CoveredFroms.GetValueOrDefault(id, FakeMarketData.CoveredFrom);
        List<(DateTimeOffset From, DateTimeOffset Until)> holes = data.Holes.GetValueOrDefault(id, []);
        List<object> covered = [];
        DateTimeOffset? run = null;
        DateTimeOffset open = Max(from, coveredFrom);
        for (; open < to && open + step <= now; open += step)
        {
            // The service covers what it has synced, whether a window had trades or not; a candle that touches a hole is
            // neither covered nor given.
            if (holes.Any(hole => hole.From < open + step && open < hole.Until))
            {
                if (run is { } start)
                {
                    covered.Add(new { from = Text(start), until = Text(open) });
                    run = null;
                }

                continue;
            }

            run ??= open;
            if (data.QuietAt?.Invoke(id, open) == true)
            {
                continue;
            }

            decimal volume = step == TimeSpan.FromMinutes(1) ? (open.Hour == 8 ? 0 : 12.5m) : 12.5m * (decimal)step.TotalMinutes;
            (decimal High, decimal Low, decimal Close)? prices = data.PricesAt?.Invoke(id, open, step);
            // A candle bigger than a minute with some minutes of unknown buys has no buyVolume and tells its known part
            // (market-data v24); a service older than v24 tells no known part.
            decimal sided = step == TimeSpan.FromMinutes(1) ? volume : volume * data.SidedShare;
            decimal? buyVolume = sided == volume ? volume * 0.48m : null;
            candles.Add(data.WithoutSidedVolumes
                ? (object)new
                {
                    openTime = Text(open),
                    open = 100.5m,
                    high = prices?.High ?? 101m,
                    low = prices?.Low ?? 100m,
                    close = prices?.Close ?? close,
                    volume,
                    turnover = volume * close,
                    buyVolume
                }
                : new
                {
                    openTime = Text(open),
                    open = 100.5m,
                    high = prices?.High ?? 101m,
                    low = prices?.Low ?? 100m,
                    close = prices?.Close ?? close,
                    volume,
                    turnover = volume * close,
                    buyVolume,
                    sidedVolume = sided,
                    sidedBuyVolume = sided * 0.48m
                });
        }

        if (run is { } last)
        {
            covered.Add(new { from = Text(last), until = Text(open) });
        }

        return Results.Json(new { loading = false, candles, covered });
    }

    public static IResult Funding(FakeMarketData data, HttpRequest request, string id)
    {
        Record(data, request, $"funding {id}");
        if (data.FundingFailure)
        {
            return Results.Problem("the fake service failed", statusCode: StatusCodes.Status500InternalServerError);
        }

        return Points(
            data,
            request,
            id,
            FundingStep,
            time => new { time = Text(time), fundingRate = decimal.Parse(FakeMarketData.RateAt(time), CultureInfo.InvariantCulture) });
    }

    public static IResult OpenInterest(FakeMarketData data, HttpRequest request, string id)
    {
        Record(data, request, $"open-interest {id}");
        return Points(data, request, id, InterestStep, time => new { time = Text(time), openInterest = 24_000m });
    }

    /// <summary>
    ///     The points of the long/short ratio (change redesign-pair-page, task 6.1): every 5 minutes, 58.12 % longs; an
    ///     instrument of <see cref="FakeMarketData.NoLongShort" /> has none and no coverage, as one the exchange tells no ratio
    ///     of.
    /// </summary>
    public static IResult LongShortRatio(FakeMarketData data, HttpRequest request, string id)
    {
        Record(data, request, $"long-short-ratio {id}");
        if (data.LongShortRestFailure)
        {
            return Results.Problem("the fake service failed", statusCode: StatusCodes.Status500InternalServerError);
        }

        if (data.NoLongShort.Contains(id))
        {
            return Results.Json(new { points = Array.Empty<object>(), coveredFrom = (string?)null, coveredUntil = (string?)null, continueFrom = (string?)null });
        }

        return Points(data, request, id, InterestStep, time => new { time = Text(time), @long = 0.5812m, @short = 0.4188m });
    }

    /// <summary>
    ///     The liquidations of an instrument as the service answers them (change redesign-pair-page, task 5.1): without
    ///     <c>interval</c> the stored minutes, with <c>interval</c> of <c>5m</c>, <c>15m</c>, <c>1h</c>, <c>4h</c> or
    ///     <c>1d</c> a row per interval with a stored minute, the sums of its minutes and <c>isValid</c> false when one of
    ///     them is; at most 1000 rows, <c>continueFrom</c> the start of the first row left out. Another interval, or a window
    ///     off the starts of the intervals in UTC: <c>400</c>.
    /// </summary>
    public static IResult Liquidations(FakeMarketData data, HttpRequest request, string id)
    {
        string? interval = request.Query["interval"];
        Record(data, request, $"liquidations {id} {interval}");
        if (data.LiquidationsFailure)
        {
            return Results.Problem("the fake service failed", statusCode: StatusCodes.Status500InternalServerError);
        }

        var step = TimeSpan.FromMinutes(1);
        if (request.Query.ContainsKey("interval"))
        {
            if (interval is "1m" || Step(interval) is not { } given)
            {
                return BadRequest("The interval must be one of 5m, 15m, 1h, 4h, 1d.");
            }

            step = given;
        }

        if (Window(request) is not ({ } from, { } to) || from >= to)
        {
            return BadRequest("from and to are required, from before to");
        }

        if (Floor(from, step) != from || Floor(to, step) != to)
        {
            return BadRequest("The window must start and end where intervals start, in UTC.");
        }

        if (data.Loading.Contains(id))
        {
            return Results.Json(new { loading = true, minutes = Array.Empty<object>() }, statusCode: StatusCodes.Status202Accepted);
        }

        List<IGrouping<DateTimeOffset, FakeLiquidation>> rows =
        [
            .. (data.Liquidations.TryGetValue(id, out List<FakeLiquidation>? minutes) ? minutes : [])
                .Where(minute => minute.Minute >= from && minute.Minute < to)
                .GroupBy(minute => Floor(minute.Minute, step))
                .OrderBy(row => row.Key)
        ];
        return Results.Json(new
        {
            minutes = rows.Take(MaxItems).Select(row => new
            {
                time = Text(row.Key),
                longs = new { volume = row.Sum(minute => minute.Longs / 100m), turnover = row.Sum(minute => minute.Longs), count = row.Sum(minute => minute.LongCount) },
                shorts = new { volume = row.Sum(minute => minute.Shorts / 100m), turnover = row.Sum(minute => minute.Shorts), count = row.Sum(minute => minute.ShortCount) },
                isValid = row.All(minute => minute.Valid)
            }),
            continueFrom = rows.Count > MaxItems ? Text(rows[MaxItems].Key) : null
        });
    }

    /// <summary>
    ///     The rate of the next payment as the service answers it (change redesign-pair-page, task 7.1): a point every 5
    ///     minutes from the coverage to now, the rate growing through the hour from 0.0001 / 12 at :00 to 0.0001 at :55;
    ///     with <c>interval</c> of <c>5m</c> to <c>1d</c> the last point of each interval at its open, at most 1000 and
    ///     <c>continueFrom</c>. Another interval, or a window off the starts of the intervals in UTC: <c>400</c>.
    /// </summary>
    public static IResult FundingRate(FakeMarketData data, HttpRequest request, string id)
    {
        string? interval = request.Query["interval"];
        Record(data, request, $"funding-rate {id} {interval}");
        if (data.FundingRateFailure)
        {
            return Results.Problem("the fake service failed", statusCode: StatusCodes.Status500InternalServerError);
        }

        TimeSpan step = InterestStep;
        if (request.Query.ContainsKey("interval"))
        {
            if (interval is "1m" || Step(interval) is not { } given)
            {
                return BadRequest("The interval must be one of 5m, 15m, 1h, 4h, 1d.");
            }

            step = given;
        }

        if (Window(request) is not ({ } from, { } to) || from >= to)
        {
            return BadRequest("from and to are required, from before to");
        }

        if (request.Query.ContainsKey("interval") && (Floor(from, step) != from || Floor(to, step) != to))
        {
            return BadRequest("The window must start and end where intervals start, in UTC.");
        }

        DateTimeOffset until = Min(to, data.Time.GetUtcNow());
        List<(DateTimeOffset Time, decimal Rate)> rows = [];
        for (DateTimeOffset time = Ceiling(Max(from, FakeMarketData.CoveredFrom), InterestStep); time < until; time += InterestStep)
        {
            DateTimeOffset open = Floor(time, step);
            decimal rate = 0.0001m * (1 + (time.Minute / 5)) / 12;
            if (rows.Count > 0 && rows[^1].Time == open)
            {
                rows[^1] = (open, rate);
            }
            else
            {
                rows.Add((open, rate));
            }
        }

        return Results.Json(new
        {
            points = rows.Take(MaxItems).Select(row => new { time = Text(row.Time), fundingRate = row.Rate }),
            continueFrom = rows.Count > MaxItems ? Text(rows[MaxItems].Time) : null
        });
    }

    // A page of points every step from the coverage, with where to read on when more than a page is in the window.
    private static IResult Points(FakeMarketData data, HttpRequest request, string id, TimeSpan step, Func<DateTimeOffset, object> point)
    {
        if (Window(request) is not ({ } from, { } to))
        {
            return BadRequest("from and to are required");
        }

        if (from >= to)
        {
            return BadRequest("from must be before to");
        }

        if (data.Loading.Contains(id))
        {
            return Results.Json(new { loading = true, points = Array.Empty<object>() }, statusCode: StatusCodes.Status202Accepted);
        }

        DateTimeOffset now = data.Time.GetUtcNow();
        DateTimeOffset until = Min(to, now);
        List<object> points = [];
        DateTimeOffset time = Ceiling(Max(from, FakeMarketData.CoveredFrom), step);
        for (; time < until && points.Count < MaxItems; time += step)
        {
            points.Add(point(time));
        }

        string? continueFrom = time < until ? Text(time) : null;
        return Results.Json(new
        {
            points,
            coveredFrom = Text(FakeMarketData.CoveredFrom),
            coveredUntil = Text(Floor(now, step)),
            continueFrom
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

    private static (DateTimeOffset? From, DateTimeOffset? To) Window(HttpRequest request)
    {
        return (Moment(request.Query["from"]), Moment(request.Query["to"]));
    }

    private static DateTimeOffset? Moment(string? text)
    {
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset moment) ? moment : null;
    }

    private static IResult BadRequest(string message)
    {
        return Results.Json(new { error = message }, statusCode: StatusCodes.Status400BadRequest);
    }

    private static TimeSpan? Step(string? interval)
    {
        return interval switch
        {
            "1m" => TimeSpan.FromMinutes(1),
            "5m" => TimeSpan.FromMinutes(5),
            "15m" => TimeSpan.FromMinutes(15),
            "1h" => TimeSpan.FromHours(1),
            "4h" => TimeSpan.FromHours(4),
            "1d" => TimeSpan.FromDays(1),
            _ => null
        };
    }

    private static DateTimeOffset Floor(DateTimeOffset moment, TimeSpan step)
    {
        return new DateTimeOffset(moment.UtcTicks - (moment.UtcTicks % step.Ticks), TimeSpan.Zero);
    }

    private static DateTimeOffset Ceiling(DateTimeOffset moment, TimeSpan step)
    {
        DateTimeOffset floor = Floor(moment, step);
        return floor == moment ? floor : floor + step;
    }

    private static DateTimeOffset Max(DateTimeOffset left, DateTimeOffset right)
    {
        return left > right ? left : right;
    }

    private static DateTimeOffset Min(DateTimeOffset left, DateTimeOffset right)
    {
        return left < right ? left : right;
    }

    private static string Text(DateTimeOffset moment)
    {
        return moment.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss+00:00", CultureInfo.InvariantCulture);
    }
}
