using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Infrastructure.Clients.MarketData;

/// <summary>
///     The order book of a pair over the REST of the market-data service (change add-pair-order-book, design.md, decision 2),
///     as its change add-order-book answers (contract read live on 2026-12-12):
///     <list type="bullet">
///         <item>
///             <c>GET api/instruments/{id}/order-book</c> — the book now: <c>time</c>, <c>bid</c>, <c>ask</c>, <c>spread</c>,
///             <c>buySlippage</c>, <c>sellSlippage</c>, <c>bidReach</c>, <c>askReach</c> (fractions; a reach only when the
///             side is not seen whole), <c>bands</c> of 0.25, 0.5, 1, 2 and 5 % in USDT with a side past the reach null,
///             <c>wallThreshold</c> in USDT, null for the first hour, and the open <c>walls</c>; a book that is not collected
///             has every value null; a spot pair Bybit did not give is <c>502</c>;
///         </item>
///         <item>
///             <c>GET api/instruments/{id}/order-book/minutes?from=&amp;to=[&amp;interval=]</c> — the minutes of the book, or
///             with <c>interval</c> one row an interval, each with <c>time</c>, <c>samples</c>, the means of the spread, the
///             slippages and the reaches and its <c>bands</c>; at most 1000 rows, read on from <c>continueFrom</c>;
///         </item>
///         <item>
///             <c>GET api/instruments/{id}/order-book/map?interval=&amp;from=&amp;to=</c> — the columns of the map of the
///             interval, each with <c>time</c>, <c>samples</c>, <c>bidFrom</c>, <c>bids</c>, <c>askFrom</c>, <c>asks</c> in
///             whole USDT by rows of <c>step</c>; at most 200, read on from <c>continueFrom</c>;
///         </item>
///         <item>
///             <c>GET api/instruments/{id}/order-book/walls?from=&amp;to=[&amp;minTurnover=][&amp;minSeconds=][&amp;cursor=]</c>
///             — the walls that stood in <c>[from, to)</c>, latest start first, at most 1000, <c>next</c> the cursor of the
///             rest. A wall has <c>side</c> (<c>bid</c>, <c>ask</c>), <c>price</c>, <c>startedAt</c>, <c>endedAt</c>,
///             <c>end</c> (null, <c>filled</c>, <c>cancelled</c>, <c>outOfView</c>, <c>lost</c>) and the sizes
///             <c>placed</c>, <c>remaining</c>, <c>filled</c>, <c>cancelled</c> in coins with <c>fills</c>.
///         </item>
///     </list>
///     Any refusal, and a service that does not answer, is a <see cref="HistoryUnavailableException" />.
/// </summary>
public sealed class RestOrderBook(HttpClient http) : IPairOrderBook
{
    /// <inheritdoc />
    public async Task<OrderBookNow> Now(string instrumentId, CancellationToken cancellation, IReadSteps? steps = null)
    {
        string path = $"api/instruments/{Uri.EscapeDataString(instrumentId)}/order-book";
        return steps is null ? await Get(path, Book, cancellation) : await steps.Run("order-book", token => Get(path, Book, token), cancellation);
    }

    /// <inheritdoc />
    public async Task<BookWallPage> Walls(string instrumentId, DateTimeOffset from, DateTimeOffset to, decimal? minTurnover, int? minSeconds, string? cursor, CancellationToken cancellation, IReadSteps? steps = null)
    {
        string path = $"api/instruments/{Uri.EscapeDataString(instrumentId)}/order-book/walls?from={Stamp(from)}&to={Stamp(to)}";
        if (minTurnover is { } turnover)
        {
            path += $"&minTurnover={turnover.ToString(CultureInfo.InvariantCulture)}";
        }

        if (minSeconds is { } seconds)
        {
            path += $"&minSeconds={seconds.ToString(CultureInfo.InvariantCulture)}";
        }

        if (cursor is not null)
        {
            path += $"&cursor={Uri.EscapeDataString(cursor)}";
        }

        return steps is null ? await Get(path, Page, cancellation) : await steps.Run("order-book walls", token => Get(path, Page, token), cancellation);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<BookMinute>> Minutes(string instrumentId, TimeSpan? interval, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
    {
        string path = $"api/instruments/{Uri.EscapeDataString(instrumentId)}/order-book/minutes";
        string? name = interval is { } length ? Domain.ValueObjects.MarketData.Timeframes.Name(length) : null;

        async Task<IReadOnlyList<BookMinute>> Read(CancellationToken token)
        {
            List<BookMinute> minutes = [];
            DateTimeOffset start = from;
            while (true)
            {
                string request = $"{path}?from={Stamp(start)}&to={Stamp(to)}{(name is null ? "" : $"&interval={name}")}";
                (IReadOnlyList<BookMinute> page, DateTimeOffset? next) = await Get(request, MinutesPage, token);
                minutes.AddRange(page);
                if (next is not { } continueFrom || continueFrom >= to || continueFrom <= start)
                {
                    return minutes;
                }

                start = continueFrom;
            }
        }

        return steps is null ? await Read(cancellation) : await steps.Run("order-book minutes", Read, cancellation);
    }

    /// <inheritdoc />
    public async Task<BookMap> Map(string instrumentId, TimeSpan interval, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
    {
        string path = $"api/instruments/{Uri.EscapeDataString(instrumentId)}/order-book/map?interval={Domain.ValueObjects.MarketData.Timeframes.Name(interval)}";

        async Task<BookMap> Read(CancellationToken token)
        {
            List<MapColumn> columns = [];
            decimal step = 0.001m;
            DateTimeOffset start = from;
            while (true)
            {
                (decimal pageStep, IReadOnlyList<MapColumn> page, DateTimeOffset? next) = await Get($"{path}&from={Stamp(start)}&to={Stamp(to)}", MapPage, token);
                step = pageStep;
                columns.AddRange(page);
                if (next is not { } continueFrom || continueFrom >= to || continueFrom <= start)
                {
                    return new BookMap(step, columns);
                }

                start = continueFrom;
            }
        }

        return steps is null ? await Read(cancellation) : await steps.Run("order-book map", Read, cancellation);
    }

    /// <inheritdoc />
    public string CursorAfter(BookWall wall)
    {
        // The cursor of the service (its WallCursor, read in its code): base64url of the ticks of the start, the side as it
        // keeps it and the price, joined by «|».
        string text = string.Join('|', wall.StartedAt.UtcTicks.ToString(CultureInfo.InvariantCulture), wall.Side == BookSide.Bid ? "Bid" : "Ask", wall.Price.ToString(CultureInfo.InvariantCulture));
        return Base64Url.EncodeToString(Encoding.UTF8.GetBytes(text));
    }

    /// <inheritdoc />
    public bool IsCursor(string text)
    {
        try
        {
            string[] parts = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(text)).Split('|');
            return parts.Length == 3
                   && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long ticks)
                   && ticks <= DateTimeOffset.MaxValue.UtcTicks
                   && parts[1] is "Bid" or "Ask"
                   && decimal.TryParse(parts[2], NumberStyles.Number, CultureInfo.InvariantCulture, out _);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private async Task<T> Get<T>(string path, Func<JsonElement, T> read, CancellationToken cancellation)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.GetAsync(path, cancellation);
        }
        catch (HttpRequestException exception)
        {
            throw new HistoryUnavailableException("The REST of the market-data service did not answer.", exception);
        }

        using (response)
        {
            string what = path.Split('?')[0].Split('/')[^1];
            if (!response.IsSuccessStatusCode)
            {
                string body = await response.Content.ReadAsStringAsync(cancellation);
                string reason = $"The REST of the market-data service answered {(int)response.StatusCode} to {what}";
                throw new HistoryUnavailableException($"{reason}: {(body.Length > 200 ? body[..200] : body)}", reason: reason);
            }

            try
            {
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation));
                return read(document.RootElement);
            }
            catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                throw new HistoryUnavailableException($"The REST of the market-data service answered {what} in a shape the stand does not read.", exception);
            }
        }
    }

    private static OrderBookNow Book(JsonElement root)
    {
        return new OrderBookNow(
            Time(root, "time"),
            Number(root, "bid"),
            Number(root, "ask"),
            Number(root, "spread"),
            Number(root, "buySlippage"),
            Number(root, "sellSlippage"),
            Number(root, "bidReach"),
            Number(root, "askReach"),
            [.. Items(root, "bands").Select(band => new BookBand(Number(band, "percent") ?? 0m, Number(band, "bid"), Number(band, "ask")))],
            Number(root, "wallThreshold"),
            [.. Items(root, "walls").Select(Wall)]);
    }

    private static (IReadOnlyList<BookMinute> Minutes, DateTimeOffset? Next) MinutesPage(JsonElement root)
    {
        IReadOnlyList<BookMinute> minutes =
        [
            .. Items(root, "minutes").Select(minute => new BookMinute(
                Time(minute, "time") ?? throw new FormatException("A minute of the book has no time."),
                minute.TryGetProperty("samples", out JsonElement samples) && samples.ValueKind == JsonValueKind.Number ? samples.GetInt32() : 0,
                Number(minute, "spread"),
                Number(minute, "buySlippage"),
                Number(minute, "sellSlippage"),
                Number(minute, "bidReach"),
                Number(minute, "askReach"),
                [.. Items(minute, "bands").Select(band => new BookBand(Number(band, "percent") ?? 0m, Number(band, "bid"), Number(band, "ask")))]))
        ];
        return (minutes, Time(root, "continueFrom"));
    }

    private static (decimal Step, IReadOnlyList<MapColumn> Columns, DateTimeOffset? Next) MapPage(JsonElement root)
    {
        static IReadOnlyList<long> Values(JsonElement column, string name)
        {
            return [.. Items(column, name).Select(value => value.ValueKind == JsonValueKind.Number ? value.GetInt64() : 0L)];
        }

        static int Whole(JsonElement column, string name)
        {
            return column.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : 0;
        }

        IReadOnlyList<MapColumn> columns =
        [
            .. Items(root, "columns").Select(column => new MapColumn(
                Time(column, "time") ?? throw new FormatException("A column of the map has no time."),
                Whole(column, "samples"),
                Whole(column, "bidFrom"),
                Values(column, "bids"),
                Whole(column, "askFrom"),
                Values(column, "asks")))
        ];
        return (Number(root, "step") ?? 0.001m, columns, Time(root, "continueFrom"));
    }

    private static BookWallPage Page(JsonElement root)
    {
        return new BookWallPage(
            [.. Items(root, "walls").Select(Wall)],
            root.TryGetProperty("next", out JsonElement next) && next.ValueKind == JsonValueKind.String ? next.GetString() : null);
    }

    private static BookWall Wall(JsonElement wall)
    {
        return new BookWall(
            wall.GetProperty("side").GetString() switch
            {
                "bid" => BookSide.Bid,
                "ask" => BookSide.Ask,
                var side => throw new FormatException($"A wall has the side {side}.")
            },
            Number(wall, "price") ?? throw new FormatException("A wall has no price."),
            Time(wall, "startedAt") ?? throw new FormatException("A wall has no start."),
            Time(wall, "endedAt"),
            wall.TryGetProperty("end", out JsonElement end) && end.ValueKind == JsonValueKind.String
                ? end.GetString() switch
                {
                    "filled" => WallEnd.Filled,
                    "cancelled" => WallEnd.Cancelled,
                    "outOfView" => WallEnd.OutOfView,
                    "lost" => WallEnd.Lost,
                    var other => throw new FormatException($"A wall ended {other}.")
                }
                : null,
            Number(wall, "placed") ?? 0m,
            Number(wall, "remaining") ?? 0m,
            Number(wall, "filled") ?? 0m,
            Number(wall, "cancelled") ?? 0m,
            wall.TryGetProperty("fills", out JsonElement fills) && fills.ValueKind == JsonValueKind.Number ? fills.GetInt32() : 0);
    }

    private static IEnumerable<JsonElement> Items(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement items) && items.ValueKind == JsonValueKind.Array ? items.EnumerateArray() : [];
    }

    // A number as the decimal text the service wrote, with an exponent too (8.6e-05); null as nothing.
    private static decimal? Number(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out JsonElement value))
        {
            return null;
        }

        string? text = value.ValueKind switch
        {
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.String => value.GetString(),
            _ => null
        };
        return text is null ? null : decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    private static DateTimeOffset? Time(JsonElement item, string name)
    {
        return item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? DateTimeOffset.Parse(value.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)
            : null;
    }

    private static string Stamp(DateTimeOffset moment)
    {
        return Uri.EscapeDataString(moment.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
    }
}
