using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Queries.MarketData;
using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.Services.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Queries.Preview;

/// <summary>
///     The preview on a share (change add-moex-shares, spec strategy-preview «Предпросмотр на акции»): by the rules of a run
///     of the exchange <c>tinvest</c> — the candles of the main session, the trading time, the refusals <c>session</c> and
///     <c>short</c> and the costs of a share. The history of a share is read at each request, not kept by the memory of the
///     preview of pairs.
/// </summary>
internal static class SharePreview
{
    /// <summary>
    ///     The share of the set of shares with <paramref name="symbol" /> as its ticker, when the shares are on; the pairs are
    ///     those the caller read. A set of shares that does not answer makes the symbol unknown (second round, finding 3).
    /// </summary>
    public static async Task<(Instrument? Share, IReadOnlyList<Instrument> Shares)> Find(IInstrumentCatalog catalog, TInvestSettings? tinvest, IReadOnlyList<Instrument> pairs, string symbol, CancellationToken cancellation)
    {
        if (tinvest is not { Enabled: true })
        {
            return (null, []);
        }

        try
        {
            IReadOnlyList<Instrument> shares = await catalog.Shares([.. pairs.Select(pair => pair.Symbol)], cancellation);
            return (shares.FirstOrDefault(share => share.Symbol == symbol), shares);
        }
        catch (HistoryUnavailableException)
        {
            return (null, []);
        }
    }

    /// <summary>
    ///     The candles of the share in the windows of its main session from the start of the data to <paramref name="end" />,
    ///     without funding and without open interest.
    /// </summary>
    public static async Task<PreviewHistory> ReadAsync(IHistorySource source, TradingCalendar calendar, Instrument share, TimeSpan timeframe, DateTimeOffset end, TimeProvider time, CancellationToken cancellation)
    {
        using var hash = new HistoryHash();
        var history = new MarketHistory(source, end, hash, time);
        HistoryRead<HistoryCandle> candles = await history.CandlesOfShare(share.Id, calendar, timeframe, HistoryPeriod.DataStart, end, cancellation);
        return new PreviewHistory(candles, new HistoryRead<HistoryPayment>([], []));
    }

    /// <summary>
    ///     The candles of the shares a graph names, by ticker; null when it names none.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, IReadOnlyList<HistoryCandle>>?> NamedAsync(
        IReadOnlyList<string> named,
        IReadOnlyList<Instrument> shares,
        IHistorySource source,
        TradingCalendar calendar,
        TimeSpan timeframe,
        DateTimeOffset end,
        TimeProvider time,
        CancellationToken cancellation)
    {
        if (named.Count == 0)
        {
            return null;
        }

        var candles = new Dictionary<string, IReadOnlyList<HistoryCandle>>(StringComparer.Ordinal);
        foreach (Instrument share in shares.Where(share => named.Contains(share.Symbol, StringComparer.Ordinal)))
        {
            candles[share.Symbol] = (await ReadAsync(source, calendar, share, timeframe, end, time, cancellation)).Candles.Items;
        }

        return candles;
    }
}
