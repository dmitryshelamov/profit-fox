using System.Text.Json;
using System.Text.Json.Serialization;

using ProfitFox.Domain.ValueObjects.Market;

namespace ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Market.Converters;

/// <summary>
///     The windows of the snapshot of a pair as <c>jsonb</c> (change add-pair-window-stats, design.md, decision 5): an array of
///     objects with the hours and the values of a window, an empty value <c>null</c>. A pair without windows is <c>NULL</c>.
///     The fractions — the changes and the share of buys — are rounded to 10 places: a division of <c>decimal</c> gives 28
///     digits, and the snapshot rewrites every row a minute.
/// </summary>
internal static class PairWindowsJson
{
    private const int FractionPlaces = 10;

    private static readonly JsonSerializerOptions Options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string? Write(IReadOnlyList<PairWindow> windows)
    {
        return windows.Count == 0
            ? null
            : JsonSerializer.Serialize(windows.Select(window => new Row(window.Hours, Fraction(window.Change), window.Turnover, window.Volume, Fraction(window.BuyShare), Fraction(window.OpenInterestChange), window.FundingSum)), Options);
    }

    public static IReadOnlyList<PairWindow> Read(string? json)
    {
        if (json is null)
        {
            return [];
        }

        Row[] rows = JsonSerializer.Deserialize<Row[]>(json, Options) ?? [];
        return rows.Length == 0 ? [] : [.. rows.Select(row => new PairWindow(row.Hours, row.Change, row.Turnover, row.Volume, row.BuyShare, row.OpenInterestChange, row.FundingSum))];
    }

    private static decimal? Fraction(decimal? value)
    {
        return value is { } fraction ? Math.Round(fraction, FractionPlaces, MidpointRounding.AwayFromZero) : null;
    }

    private sealed record Row(
        [property: JsonPropertyName("hours")] int Hours,
        [property: JsonPropertyName("change")] decimal? Change,
        [property: JsonPropertyName("turnover")] decimal? Turnover,
        [property: JsonPropertyName("volume")] decimal? Volume,
        [property: JsonPropertyName("buyShare")] decimal? BuyShare,
        [property: JsonPropertyName("openInterestChange")] decimal? OpenInterestChange,
        [property: JsonPropertyName("fundingSum")] decimal? FundingSum);
}
