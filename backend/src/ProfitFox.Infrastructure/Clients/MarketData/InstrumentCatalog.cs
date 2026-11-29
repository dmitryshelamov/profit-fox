using System.Globalization;
using System.Text.Json;

using Microsoft.Extensions.Logging;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Infrastructure.Clients.MarketData;

/// <summary>
///     The set of pairs of the bench (spec market-history): linear Bybit perpetual contracts quoted in USDT that are listed
///     now, from <c>GET api/instruments/bybit</c> of the market-data service. Delisted pairs are not there, so every report
///     warns about survivors. The set of shares (change add-moex-shares, design.md, decision 1) comes from
///     <c>GET api/instruments/tinvest</c> when the shares are on, and is empty without asking the service when they are off.
/// </summary>
public sealed class InstrumentCatalog(HttpClient http, TInvestSettings? tinvest = null, ILogger? logger = null) : IInstrumentCatalog
{
    public async Task<IReadOnlyList<Instrument>> LinearUsdtPerpetuals(CancellationToken cancellation)
    {
        return Parse(await Answer("api/instruments/bybit", cancellation));
    }

    public async Task<IReadOnlyList<Instrument>> Shares(CancellationToken cancellation)
    {
        if (tinvest is not { Enabled: true })
        {
            return [];
        }

        IReadOnlyList<Instrument> pairs = await LinearUsdtPerpetuals(cancellation);
        (IReadOnlyList<Instrument> shares, IReadOnlyList<string> clashes) = ParseShares(await Answer("api/instruments/tinvest", cancellation), pairs.Select(pair => pair.Symbol));
        foreach (string ticker in clashes)
        {
            logger?.LogWarning("The share {Ticker} is left out of the set of shares: a pair of the set of pairs has the same symbol.", ticker);
        }

        return shares;
    }

    /// <summary>
    ///     The bench pairs of a catalog answer, ordered by symbol, each with the kind of its Bybit type <c>listing.symbolType</c>
    ///     (change add-instrument-kind-filter, design.md, decision 2); without the field a pair is crypto.
    /// </summary>
    public static IReadOnlyList<Instrument> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        List<Instrument> instruments = [];
        foreach (JsonElement item in document.RootElement.EnumerateArray())
        {
            JsonElement listing = item.GetProperty("listing");
            if (!Delisted(item)
                && Text(listing, "category") == "Linear"
                && Text(listing, "contractType") == "LinearPerpetual"
                && Text(listing, "quoteAsset") == "USDT"
                && Text(listing, "status") == "Trading")
            {
                instruments.Add(new Instrument(item.GetProperty("id").GetString()!, Text(listing, "symbol")!, InstrumentKinds.Of(Text(listing, "symbolType"))));
            }
        }

        return [.. instruments.OrderBy(instrument => instrument.Symbol, StringComparer.Ordinal)];
    }

    /// <summary>
    ///     The shares of a catalog answer of T-Invest, ordered by ticker (spec market-history «Набор акций», «Условия акции»):
    ///     every listed share under <c>listing.ticker</c> with <c>listing.uid</c>, the name (empty without one), the lot
    ///     <c>rules.quantityStep</c>, the step of the price <c>rules.tickSize</c> and <c>shortEnabled</c> (false without it).
    ///     A share with a date of delisting is not there, nor one whose ticker is the symbol of a pair of
    ///     <paramref name="pairs" />: those tickers are given apart.
    /// </summary>
    public static (IReadOnlyList<Instrument> Shares, IReadOnlyList<string> Clashes) ParseShares(string json, IEnumerable<string> pairs)
    {
        var symbols = new HashSet<string>(pairs, StringComparer.Ordinal);
        using var document = JsonDocument.Parse(json);
        List<Instrument> shares = [];
        List<string> clashes = [];
        foreach (JsonElement item in document.RootElement.EnumerateArray())
        {
            if (Delisted(item) || !item.TryGetProperty("listing", out JsonElement listing) || Text(listing, "ticker") is not { Length: > 0 } ticker)
            {
                continue;
            }

            if (symbols.Contains(ticker))
            {
                clashes.Add(ticker);
                continue;
            }

            JsonElement rules = item.TryGetProperty("rules", out JsonElement found) ? found : default;
            var terms = new ShareTerms(
                Text(listing, "uid") ?? Text(item, "uid") ?? "",
                Text(item, "name") ?? Text(listing, "name") ?? "",
                Number(rules, "quantityStep") ?? 1,
                Number(rules, "tickSize") ?? 0,
                Flag(item, "shortEnabled") ?? Flag(listing, "shortEnabled") ?? false);
            shares.Add(Instrument.ShareOf(item.GetProperty("id").GetString()!, ticker, terms));
        }

        return ([.. shares.OrderBy(share => share.Symbol, StringComparer.Ordinal)], clashes);
    }

    private async Task<string> Answer(string path, CancellationToken cancellation)
    {
        try
        {
            return await http.GetStringAsync(path, cancellation);
        }
        catch (HttpRequestException exception)
        {
            throw new HistoryUnavailableException("The instrument catalog of the market-data service did not answer.", exception);
        }
    }

    private static bool Delisted(JsonElement item)
    {
        return item.TryGetProperty("delistedAt", out JsonElement delistedAt) && delistedAt.ValueKind != JsonValueKind.Null;
    }

    private static string? Text(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static decimal? Number(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number => value.GetDecimal(),
            JsonValueKind.String => decimal.Parse(value.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture),
            _ => null
        };
    }

    private static bool? Flag(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;
    }
}
