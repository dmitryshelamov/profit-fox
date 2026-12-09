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
///     <para>
///         An answer that cannot be read — not JSON, or not an array — is the catalog that did not answer
///         (<see cref="HistoryUnavailableException" />), and an item that cannot be read — not an object, without an id — is left
///         out with a warning (third round of add-moex-shares, finding N4): neither is an error of the bench. A good answer
///         gives what it gave.
///     </para>
/// </summary>
public sealed class InstrumentCatalog(HttpClient http, TInvestSettings? tinvest = null, ILogger? logger = null) : IInstrumentCatalog
{
    public async Task<IReadOnlyList<Instrument>> LinearUsdtPerpetuals(CancellationToken cancellation)
    {
        (IReadOnlyList<Instrument> pairs, IReadOnlyList<string> left) = ParsePairs(await Answer("api/instruments/bybit", cancellation));
        foreach (string reason in left)
        {
            logger?.LogWarning("{Reason}", reason);
        }

        return pairs;
    }

    public async Task<IReadOnlyList<Instrument>> Shares(CancellationToken cancellation)
    {
        return tinvest is { Enabled: true } ? await Shares([.. (await LinearUsdtPerpetuals(cancellation)).Select(pair => pair.Symbol)], cancellation) : [];
    }

    public async Task<IReadOnlyList<Instrument>> Shares(IReadOnlyCollection<string> pairs, CancellationToken cancellation)
    {
        if (tinvest is not { Enabled: true })
        {
            return [];
        }

        (IReadOnlyList<Instrument> shares, IReadOnlyList<string> left) = ParseShares(await Answer("api/instruments/tinvest", cancellation), pairs);
        foreach (string reason in left)
        {
            logger?.LogWarning("{Reason}", reason);
        }

        return shares;
    }

    public async Task<CoinInstruments?> Coin(string symbol, CancellationToken cancellation)
    {
        return ParseCoin(await Answer("api/instruments/bybit", cancellation), symbol);
    }

    /// <summary>
    ///     The instruments of the coin of the USDT perpetual <paramref name="symbol" /> in a catalog answer (change
    ///     redesign-pair-page, design.md, decision 10): by the fields of the catalog — the base coin <c>listing.baseAsset</c>,
    ///     the quote, the category and the type of the contract —, not by the symbol, the listed spot pair of the coin quoted
    ///     in USDT and the listed linear perpetual quoted in USDC. Null when the symbol is no listed USDT perpetual with a base
    ///     coin.
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The answer is not a JSON array.</exception>
    public static CoinInstruments? ParseCoin(string json, string symbol)
    {
        using JsonDocument document = Document(json, "pairs");
        List<Listed> listed = [];
        foreach (JsonElement item in document.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("listing", out JsonElement listing)
                || Delisted(item)
                || Text(listing, "status") != "Trading"
                || Text(item, "id") is not { Length: > 0 } id
                || Text(listing, "symbol") is not { Length: > 0 } name
                || Text(listing, "category") is not { } category
                || Text(listing, "quoteAsset") is not { } quote
                || Text(listing, "baseAsset") is not { Length: > 0 } coin)
            {
                continue;
            }

            listed.Add(new Listed(id, name, category, Text(listing, "contractType"), quote, coin));
        }

        if (listed.FirstOrDefault(item => item.Symbol == symbol && item.IsPerpetual && item.Quote == "USDT") is not { } pair)
        {
            return null;
        }

        Listed? spot = listed.FirstOrDefault(item => item.Base == pair.Base && item.Category == "Spot" && item.Quote == "USDT");
        Listed? usdc = listed.FirstOrDefault(item => item.Base == pair.Base && item.IsPerpetual && item.Quote == "USDC");
        return new CoinInstruments(pair.Base, spot?.Instrument, usdc?.Instrument);
    }

    // A listed item of the catalog of Bybit with the fields a coin is matched by.
    private sealed record Listed(string Id, string Symbol, string Category, string? Contract, string Quote, string Base)
    {
        public bool IsPerpetual => Category == "Linear" && Contract == "LinearPerpetual";

        public Instrument Instrument => new Instrument(Id, Symbol);
    }

    /// <summary>
    ///     The bench pairs of a catalog answer, ordered by symbol, each with the kind of its Bybit type <c>listing.symbolType</c>
    ///     (change add-instrument-kind-filter, design.md, decision 2); without the field a pair is crypto.
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The answer is not a JSON array.</exception>
    public static IReadOnlyList<Instrument> Parse(string json)
    {
        return ParsePairs(json).Pairs;
    }

    /// <summary>
    ///     The bench pairs of a catalog answer as <see cref="Parse" /> gives them, and why an item that is a bench pair by its
    ///     listing was left out: it has no id or no symbol. An item that is not an object or has no listing is no pair.
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The answer is not a JSON array.</exception>
    public static (IReadOnlyList<Instrument> Pairs, IReadOnlyList<string> Left) ParsePairs(string json)
    {
        using JsonDocument document = Document(json, "pairs");
        List<Instrument> instruments = [];
        List<string> left = [];
        foreach (JsonElement item in document.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("listing", out JsonElement listing)
                || Delisted(item)
                || Text(listing, "category") != "Linear"
                || Text(listing, "contractType") != "LinearPerpetual"
                || Text(listing, "quoteAsset") != "USDT"
                || Text(listing, "status") != "Trading")
            {
                continue;
            }

            if (Text(item, "id") is not { Length: > 0 } id || Text(listing, "symbol") is not { Length: > 0 } symbol)
            {
                left.Add($"The pair {Text(listing, "symbol") ?? Text(item, "id") ?? "without a symbol"} is left out of the set of pairs: the catalog gives no id or no symbol.");
                continue;
            }

            instruments.Add(new Instrument(id, symbol, InstrumentKinds.Of(Text(listing, "symbolType"))));
        }

        return ([.. instruments.OrderBy(instrument => instrument.Symbol, StringComparer.Ordinal)], left);
    }

    /// <summary>
    ///     The shares of a catalog answer of T-Invest, ordered by ticker (spec market-history «Набор акций», «Условия акции»).
    ///     An item of the service is <c>{ id, listing: { exchange, uid, ticker, rules: { tickSize, quantityStep, minQuantity,
    ///     minAmount }, name, shortEnabled }, firstSeenAt, delistedAt }</c>: everything but the id and the dates is inside
    ///     <c>listing</c>. Every listed item of <c>tinvest</c> is a share under <c>listing.ticker</c> with <c>listing.uid</c>, the
    ///     name (empty without one), the lot <c>rules.quantityStep</c>, the step of the price <c>rules.tickSize</c> and
    ///     <c>shortEnabled</c> (false without it). A share with a date of delisting is not there. A share without an id, without
    ///     a uid, without a positive lot or without a positive step of the price is left out and never given a default, nor is
    ///     one whose ticker is the symbol of a pair of <paramref name="pairs" />: each of those is given apart with the reason.
    ///     An item that is not an object is no share.
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The answer is not a JSON array.</exception>
    public static (IReadOnlyList<Instrument> Shares, IReadOnlyList<string> Left) ParseShares(string json, IEnumerable<string> pairs)
    {
        var symbols = new HashSet<string>(pairs, StringComparer.Ordinal);
        using JsonDocument document = Document(json, "shares");
        List<Instrument> shares = [];
        List<string> left = [];
        foreach (JsonElement item in document.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || Delisted(item)
                || !item.TryGetProperty("listing", out JsonElement listing)
                || Text(listing, "exchange") != "tinvest"
                || Text(listing, "ticker") is not { Length: > 0 } ticker)
            {
                continue;
            }

            if (symbols.Contains(ticker))
            {
                left.Add($"The share {ticker} is left out of the set of shares: a pair of the set of pairs has the same symbol.");
                continue;
            }

            JsonElement rules = listing.TryGetProperty("rules", out JsonElement found) ? found : default;
            if (Text(item, "id") is not { Length: > 0 })
            {
                left.Add($"The share {ticker} is left out of the set of shares: the catalog gives no id.");
                continue;
            }

            string? missing = Text(listing, "uid") is not { Length: > 0 } ? "the uid"
                : Number(rules, "quantityStep") is not > 0 ? "the lot (listing.rules.quantityStep)"
                : Number(rules, "tickSize") is not > 0 ? "the step of the price (listing.rules.tickSize)"
                : null;
            if (missing is not null)
            {
                left.Add($"The share {ticker} is left out of the set of shares: the catalog gives no positive {missing}.");
                continue;
            }

            var terms = new ShareTerms(
                Text(listing, "uid")!,
                Text(listing, "name") ?? "",
                Number(rules, "quantityStep")!.Value,
                Number(rules, "tickSize")!.Value,
                Flag(listing, "shortEnabled") ?? false);
            shares.Add(Instrument.ShareOf(Text(item, "id")!, ticker, terms));
        }

        return ([.. shares.OrderBy(share => share.Symbol, StringComparer.Ordinal)], left);
    }

    // The answer of a catalog as a JSON array; one that is not JSON or not an array is the catalog that did not answer.
    private static JsonDocument Document(string json, string what)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new HistoryUnavailableException($"The catalog of {what} of the market-data service gave an answer that is not JSON.", exception);
        }

        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            JsonValueKind kind = document.RootElement.ValueKind;
            document.Dispose();
            throw new HistoryUnavailableException($"The catalog of {what} of the market-data service gave {kind} instead of an array of instruments.");
        }

        return document;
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
        // A number a decimal does not hold is no number.
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out decimal number)
            ? number
            : null;
    }

    private static bool? Flag(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;
    }
}
