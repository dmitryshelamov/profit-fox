using System.Text.Json;
using System.Text.Json.Serialization;

using ProfitFox.Domain.ValueObjects.Candidates;

namespace ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Candidates.Converters;

/// <summary>
///     A book of a moment of an attempt as <c>jsonb</c> (change use-live-book-in-candidate-pilot, design.md, decision 5): the
///     time of the exchange, the time read and the levels of each side as pairs of the price and the quantity, from the best.
///     The pair is that of the attempt.
/// </summary>
internal static class CandidateBookJson
{
    private static readonly JsonSerializerOptions Options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string? Write(OrderBookSnapshot? book)
    {
        return book is null
            ? null
            : JsonSerializer.Serialize(new Row(book.ExchangeAt, book.ReceivedAt, [.. book.Bids.Select(Level)], [.. book.Asks.Select(Level)]), Options);
    }

    public static OrderBookSnapshot? Read(string? json, string symbol)
    {
        if (json is null)
        {
            return null;
        }

        Row row = JsonSerializer.Deserialize<Row>(json, Options) ?? throw new JsonException("A book of an attempt is empty.");
        return new OrderBookSnapshot(symbol, [.. row.Bids.Select(Level)], [.. row.Asks.Select(Level)], row.ExchangeAt, row.ReceivedAt);
    }

    private static decimal[] Level(BookLevel level)
    {
        return [level.Price, level.Size];
    }

    private static BookLevel Level(decimal[] level)
    {
        return new BookLevel(level[0], level[1]);
    }

    private sealed record Row(
        [property: JsonPropertyName("exchangeAt")] DateTimeOffset ExchangeAt,
        [property: JsonPropertyName("receivedAt")] DateTimeOffset ReceivedAt,
        [property: JsonPropertyName("bids")] decimal[][] Bids,
        [property: JsonPropertyName("asks")] decimal[][] Asks);
}
