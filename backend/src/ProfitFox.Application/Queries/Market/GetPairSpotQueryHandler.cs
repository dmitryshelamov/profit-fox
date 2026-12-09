using System.Globalization;

using MediatR;

using Microsoft.Extensions.Logging;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Execution;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The tab «Спот и монета» of a pair (change redesign-pair-page, spec pair-spot; design.md, decisions 6 and 10). The
///     contract is that of the snapshot of the header — its turnover of 24 hours, the net buys of its windows of 1, 4 and 24
///     hours and its open interest —, so that the tab tells the figures the header does. The catalog finds the spot pair and
///     the USDC perpetual of the coin — the catalog read under the limit of the page and kept 5 minutes for all pairs —; the
///     spot is read as 288 candles of <c>5m</c> with their buy volume, the basis from the
///     last 10 closed minutes of both markets, the USDC perpetual by its last point of open interest. The answer is kept 60
///     seconds, one that still loads 5 seconds; a failure of the service is that of the request. A share of MOEX has an
///     empty answer and nothing is asked (decision 12).
/// </summary>
internal sealed class GetPairSpotQueryHandler(
    ChartPairs pairs,
    IInstrumentCatalog catalog,
    IMarketPairRepository market,
    IRecentHistory history,
    TimeProvider time,
    AnswerMemory memory,
    PageReads? reads = null,
    ILogger<GetPairSpotQueryHandler>? logger = null) : IRequestHandler<GetPairSpotQuery, PairSpotInternal?>
{
    /// <summary>
    ///     How long the answer of a pair is kept.
    /// </summary>
    public static readonly TimeSpan Keep = TimeSpan.FromSeconds(60);

    /// <summary>
    ///     How long the catalog read is kept for all pairs.
    /// </summary>
    public static readonly TimeSpan CatalogKeep = TimeSpan.FromMinutes(5);

    private const int SpotCandles = 288;
    private const int BasisMinutes = 10;
    private const decimal BuyCover = 0.9m;
    private const decimal Flat = 0.01m;
    private const decimal SamePrice = 0.2m;
    private static readonly int[] PeriodHours = [1, 4, 24];
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);
    private static readonly PairSpotInternal Empty = new PairSpotInternal(false, null, null, null, null, null, [], []);

    /// <summary>
    ///     Who leads the price over a period by the signs of the two net buys (spec «Кто ведёт цену»): a value under 1 % of the
    ///     turnover of its market over the period is zero, and with a zero or an empty value there is no word.
    /// </summary>
    public static SpotLeader? LeaderOf(decimal? contractNet, decimal? contractTurnover, decimal? spotNet, decimal? spotTurnover)
    {
        int contract = SignOf(contractNet, contractTurnover);
        int spot = SignOf(spotNet, spotTurnover);
        return (contract, spot) switch
        {
            (1, 1) => SpotLeader.BothBuy,
            (-1, -1) => SpotLeader.BothSell,
            (1, -1) => SpotLeader.FuturesBuySpotSells,
            (-1, 1) => SpotLeader.SpotBuysFuturesSells,
            _ => null
        };
    }

    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public async Task<PairSpotInternal?> Handle(GetPairSpotQuery request, CancellationToken cancellationToken)
    {
        if (await pairs.Find(request.Symbol, cancellationToken) is not { } pair)
        {
            return null;
        }

        if (pair.Exchange == Exchange.TInvest)
        {
            return Empty;
        }

        return await memory.Get($"spot:{pair.Id}", Keep, () => Read(pair, request.Symbol), answer => answer.Loading, cancellationToken);
    }

    private async Task<PairSpotInternal> Read(Instrument pair, string symbol)
    {
        DateTimeOffset now = time.GetUtcNow();
        IReadSteps steps = (reads ?? new PageReads(time)).Of(symbol);
        CoinInstruments? coin = (await memory.Get("spot-catalog", CatalogKeep, () => Catalog(steps), null, CancellationToken.None)).Of(symbol);
        MarketPair? snapshot = (await market.FindAsync(symbol, CancellationToken.None))?.Pair;
        Instrument? spot = coin?.Spot;
        Instrument? usdc = coin?.UsdcPerpetual;

        // The minutes of the contract serve the basis only (review of group 9): without a spot pair they are not read.
        Task<RecentRead<HistoryCandle>> contractMinutes = spot is null ? Task.FromResult(RecentRead<HistoryCandle>.StillLoading) : Within(steps, "spot-basis-contract", token => history.Candles(pair.Id, Minute, now, BasisMinutes, token));
        Task<RecentRead<HistoryCandle>> spotMinutes = spot is null ? Task.FromResult(RecentRead<HistoryCandle>.StillLoading) : Within(steps, "spot-basis-spot", token => history.Candles(spot.Id, Minute, now, BasisMinutes, token));
        Task<RecentRead<HistoryCandle>> spotCandles = spot is null ? Task.FromResult(RecentRead<HistoryCandle>.StillLoading) : Within(steps, "spot-candles", token => history.Candles(spot.Id, FiveMinutes, now, SpotCandles, token));
        Task<RecentRead<OpenInterestPoint>> usdcInterest = usdc is null ? Task.FromResult(RecentRead<OpenInterestPoint>.StillLoading) : Within(steps, "spot-usdc-oi", token => history.OpenInterest(usdc.Id, FiveMinutes, now, 3, token, steps));
        await Task.WhenAll(contractMinutes, spotMinutes, spotCandles, usdcInterest);

        // A spot whose price is more than 20 % off the price of a coin of the contract is no spot of the coin (review of
        // group 9): a coin of the same name, or a multiplier taken off by mistake.
        decimal multiplier = coin?.Multiplier ?? 1;
        if (spot is not null && Apart((await contractMinutes).Items, (await spotMinutes).Items, (await spotCandles).Items, snapshot, multiplier, now) is { } apart)
        {
            logger?.LogWarning(
                "The spot pair {Spot} is not taken for {Symbol}: the price of a coin of the contract, {Contract}, is more than 20 % off that of the spot, {Price}.",
                spot.Symbol,
                symbol,
                apart.Contract,
                apart.Spot);
            spot = null;
        }

        bool loading = (spot is not null && ((await contractMinutes).Loading || (await spotMinutes).Loading || (await spotCandles).Loading))
            || (usdc is not null && (await usdcInterest).Loading);

        (decimal? basis, DateTimeOffset? minute) = spot is null ? (null, null) : Basis((await contractMinutes).Items, (await spotMinutes).Items, multiplier, now);
        List<ClosedCandle> candles = spot is null || (await spotCandles).Loading ? [] : Closed((await spotCandles).Items, FiveMinutes, now);
        bool spotRead = spot is not null && !(await spotCandles).Loading;
        var end = new DateTimeOffset(now.UtcTicks - (now.UtcTicks % FiveMinutes.Ticks), TimeSpan.Zero);
        List<SpotPeriodInternal> periods = [];
        foreach (int hours in PeriodHours)
        {
            PairWindow? window = snapshot?.Windows.FirstOrDefault(item => item.Minutes == hours * 60);
            (decimal turnover, decimal? net) = Sums((await spotCandles).Items, candles, end - TimeSpan.FromHours(hours));
            decimal? spotNet = spotRead ? net : null;
            periods.Add(new SpotPeriodInternal(hours, window?.NetBuys, spotNet, LeaderOf(window?.NetBuys, window?.Turnover, spotNet, spotRead ? turnover : null)));
        }

        decimal? spotTurnover = spotRead ? Sums((await spotCandles).Items, candles, end - TimeSpan.FromHours(24)).Turnover : null;
        return new PairSpotInternal(
            loading,
            spot?.Symbol,
            basis,
            minute,
            snapshot?.Turnover24h,
            spotTurnover,
            periods,
            Interest(symbol, snapshot, usdc, usdc is null ? null : await usdcInterest, multiplier, coin?.UsdcMultiplier ?? 1)) { Coin = coin?.BaseAsset };
    }

    // The price of a coin of the contract and that of the spot when they are more than 20 % apart; null when they are not or
    // one of them is unknown. The contract by its last closed minute or the snapshot, the spot by its last closed minute or
    // candle of 5 minutes.
    private static (decimal Contract, decimal Spot)? Apart(IReadOnlyList<HistoryCandle> contractMinutes, IReadOnlyList<HistoryCandle> spotMinutes, IReadOnlyList<HistoryCandle> spotCandles, MarketPair? snapshot, decimal multiplier, DateTimeOffset now)
    {
        decimal? contract = Closed(contractMinutes, Minute, now).LastOrDefault()?.Close ?? snapshot?.Price;
        decimal? spot = Closed(spotMinutes, Minute, now).LastOrDefault()?.Close ?? Closed(spotCandles, FiveMinutes, now).LastOrDefault()?.Close;
        if (contract is not { } whole || spot is not { } price || whole <= 0 || price <= 0)
        {
            return null;
        }

        decimal coin = whole / multiplier;
        return Math.Abs((coin / price) - 1) > SamePrice ? (coin, price) : null;
    }

    // The catalog under the limit of the page (review of group 9): out of time, or cut by the timeout of its client, it is a
    // service that did not answer, as in ChartPairs.
    private async Task<CoinIndex> Catalog(IReadSteps steps)
    {
        try
        {
            return await steps.Run("catalog", token => catalog.Coins(token), CancellationToken.None);
        }
        catch (ReadTimedOutException exception)
        {
            throw new HistoryUnavailableException($"The instrument catalog of the market-data service did not answer in {(long)PageReads.Limit.TotalSeconds} s.", exception, dropped: true);
        }
        catch (OperationCanceledException exception)
        {
            throw new HistoryUnavailableException("The instrument catalog of the market-data service did not answer in the time of its client.", exception, dropped: true);
        }
    }

    // The basis of the closes of the last closed minute both markets traded in; none when the last minute of one of them is
    // older than 5 minutes (spec «Базис»).
    private static (decimal? Basis, DateTimeOffset? Minute) Basis(IReadOnlyList<HistoryCandle> contract, IReadOnlyList<HistoryCandle> spot, decimal multiplier, DateTimeOffset now)
    {
        List<ClosedCandle> contractMinutes = Closed(contract, Minute, now);
        List<ClosedCandle> spotMinutes = Closed(spot, Minute, now);
        if (contractMinutes.Count == 0 || spotMinutes.Count == 0 || now - contractMinutes[^1].CloseTime > FiveMinutes || now - spotMinutes[^1].CloseTime > FiveMinutes)
        {
            return (null, null);
        }

        var spotByMinute = spotMinutes.ToDictionary(candle => candle.OpenTime);
        ClosedCandle? common = contractMinutes.LastOrDefault(candle => spotByMinute.ContainsKey(candle.OpenTime));
        if (common is null || spotByMinute[common.OpenTime].Close <= 0)
        {
            return (null, null);
        }

        // The price of a coin of the contract: a contract of 1000 coins divided by 1000 (review of group 9).
        return ((common.Close / multiplier / spotByMinute[common.OpenTime].Close) - 1, common.OpenTime);
    }

    // The turnover of the spot candles opened from `start` and their net buys: the turnover the buyers started less that the
    // sellers started, the turnover of a candle split by the share of its volume the buyers started, over the candles that
    // told their buy volume; empty when they hold less than 90 % of the volume (spec «Чистые покупки контракта и спота»).
    private static (decimal Turnover, decimal? Net) Sums(IReadOnlyList<HistoryCandle> read, List<ClosedCandle> candles, DateTimeOffset start)
    {
        var byOpen = read.ToDictionary(candle => candle.OpenTime);
        decimal turnover = 0;
        decimal volume = 0;
        decimal known = 0;
        decimal net = 0;
        foreach (ClosedCandle candle in candles.Where(candle => candle.OpenTime >= start && candle.Volume > 0))
        {
            decimal candleTurnover = byOpen.TryGetValue(candle.OpenTime, out HistoryCandle? told) && told.Turnover is { } text
                ? decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture)
                : candle.Volume * candle.Close;
            turnover += candleTurnover;
            volume += candle.Volume;
            if (candle.BuyVolume is { } buy)
            {
                known += candle.Volume;
                net += candleTurnover * ((2 * buy / candle.Volume) - 1);
            }
        }

        return (turnover, volume > 0 && known >= volume * BuyCover ? net : null);
    }

    // The open interest of the coin (spec «OI монеты»): the USDT contract as the header tells it, the USDC perpetual by its
    // last point at the price of a coin, and the share of each of the sum in dollars with two contracts; the amounts in coins
    // of the coin, a unit of a contract holding as many as its multiplier (review of group 9).
    private static List<CoinInterestInternal> Interest(string symbol, MarketPair? snapshot, Instrument? usdc, RecentRead<OpenInterestPoint>? usdcRead, decimal multiplier, decimal usdcMultiplier)
    {
        decimal? usdtUsd = snapshot?.OpenInterestUsdt ?? (snapshot?.OpenInterest is { } coins ? coins * snapshot.Price : null);
        List<CoinInterestInternal> contracts = [new CoinInterestInternal(symbol, "USDT", snapshot?.OpenInterest * multiplier, usdtUsd, null)];
        if (usdc is null)
        {
            return contracts;
        }

        decimal? usdcCoins = usdcRead is { Loading: false, Items.Count: > 0 } read ? read.Items[^1].Value * usdcMultiplier : null;
        decimal? usdcUsd = usdcCoins is { } held && snapshot is not null ? held * snapshot.Price / multiplier : null;
        decimal? sum = usdtUsd is { } a && usdcUsd is { } b && a + b > 0 ? a + b : null;
        return
        [
            contracts[0] with { Share = sum is { } total ? usdtUsd / total : null },
            new CoinInterestInternal(usdc.Symbol, "USDC", usdcCoins, usdcUsd, sum is { } whole ? usdcUsd / whole : null)
        ];
    }

    private static List<ClosedCandle> Closed(IEnumerable<HistoryCandle> candles, TimeSpan interval, DateTimeOffset now)
    {
        return [.. candles.Where(candle => candle.HasTrades).Select(candle => candle.ToClosedCandle(interval)).Where(candle => candle.CloseTime <= now).OrderBy(candle => candle.OpenTime)];
    }

    private static int SignOf(decimal? net, decimal? turnover)
    {
        if (net is not { } value || turnover is not { } total || total <= 0 || Math.Abs(value) < total * Flat)
        {
            return 0;
        }

        return Math.Sign(value);
    }

    // A read under the limit of the page: out of time, it is still loading.
    private static async Task<RecentRead<T>> Within<T>(IReadSteps steps, string step, Func<CancellationToken, Task<RecentRead<T>>> read)
    {
        try
        {
            return await steps.Run(step, read, CancellationToken.None);
        }
        catch (ReadTimedOutException)
        {
            return RecentRead<T>.StillLoading;
        }
    }
}
