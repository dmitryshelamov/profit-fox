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
///     The tab «Спот и монета» of a pair (change redesign-pair-page, spec pair-spot; design.md, decisions 6, 10 and 13). The
///     turnover and the open interest of the contract are those of the snapshot of the header. The catalog finds the spot pair
///     and the USDC perpetual of the coin — the catalog read under the limit of the page and kept 5 minutes for all pairs —.
///     With a spot pair both markets are read by six reads of candles with their buy volume — 1m, 5m, 1h, 4h, 1d of a year and
///     1d of the year before —, the net buys of each period counted from the candles of its interval up to the last one
///     closed; the daily reads are kept for their day, the closed days not changing. The basis is that of the last minutes of
///     both markets, the USDC perpetual by its last point of open interest. The answer is kept 60 seconds, one that still
///     loads 5 seconds; a failure of the service is that of the request. A share of MOEX has an empty answer and nothing is
///     asked (decision 12).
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

    private const decimal BuyCover = 0.9m;
    private const decimal Flat = 0.01m;
    private const decimal SamePrice = 0.2m;

    // The days of a year, read twice: the year and the year before it.
    private const int YearDays = 365;

    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan FourHours = TimeSpan.FromHours(4);
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    // The periods of the table in minutes and the interval of the candles each is counted from (spec «Чистые покупки
    // контракта и спота»; design.md, decision 13).
    private static readonly (int Minutes, TimeSpan Interval)[] Periods =
    [
        (5, Minute), (15, Minute), (60, Minute), (240, FiveMinutes), (720, FiveMinutes), (1440, FiveMinutes), (4320, Hour), (10080, Hour), (43200, FourHours),
        (129600, Day), (525600, Day)
    ];

    // The reads below a day: each holds its longest period and the one before it.
    private static readonly (TimeSpan Interval, int Limit)[] Reads = [(Minute, 120), (FiveMinutes, 576), (Hour, 336), (FourHours, 360)];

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

        // Without a spot pair the table is not shown: no candles are read (review of group 9).
        Task<MarketCandles?> contractCandles = spot is null ? Task.FromResult<MarketCandles?>(null) : Candles(pair, steps, now);
        Task<MarketCandles?> spotCandles = spot is null ? Task.FromResult<MarketCandles?>(null) : Candles(spot, steps, now);
        Task<RecentRead<OpenInterestPoint>> usdcInterest = usdc is null ? Task.FromResult(RecentRead<OpenInterestPoint>.StillLoading) : Within(steps, "spot-usdc-oi", token => history.OpenInterest(usdc.Id, FiveMinutes, now, 3, token, steps));
        await Task.WhenAll(contractCandles, spotCandles, usdcInterest);
        MarketCandles? contract = await contractCandles;
        MarketCandles? spotRead = await spotCandles;

        // A spot whose price is more than 20 % off the price of a coin of the contract is no spot of the coin (review of
        // group 9): a coin of the same name, or a multiplier taken off by mistake.
        decimal multiplier = coin?.Multiplier ?? 1;
        if (spot is not null && contract is not null && spotRead is not null
            && Apart(contract.Of(Minute).Items, spotRead.Of(Minute).Items, spotRead.Of(FiveMinutes).Items, snapshot, multiplier, now) is { } apart)
        {
            logger?.LogWarning(
                "The spot pair {Spot} is not taken for {Symbol}: the price of a coin of the contract, {Contract}, is more than 20 % off that of the spot, {Price}.",
                spot.Symbol,
                symbol,
                apart.Contract,
                apart.Spot);
            spot = null;
        }

        bool both = spot is not null && contract is not null && spotRead is not null;
        bool loading = (both && (contract!.Loading || spotRead!.Loading)) || (usdc is not null && (await usdcInterest).Loading);
        (decimal? basis, DateTimeOffset? minute) = !both || contract!.Of(Minute).Loading || spotRead!.Of(Minute).Loading
            ? (null, null)
            : Basis(contract.Of(Minute).Items, spotRead.Of(Minute).Items, multiplier, now);
        List<SpotPeriodInternal> periods = [];
        foreach ((int minutes, TimeSpan interval) in Periods)
        {
            PeriodSums? contractSums = both ? contract!.Sums(interval, TimeSpan.FromMinutes(minutes), now) : null;
            PeriodSums? spotSums = both ? spotRead!.Sums(interval, TimeSpan.FromMinutes(minutes), now) : null;
            periods.Add(new SpotPeriodInternal(
                minutes,
                contractSums?.Net,
                contractSums?.Change,
                spotSums?.Net,
                spotSums?.Change,
                LeaderOf(contractSums?.Net, contractSums?.Turnover, spotSums?.Net, spotSums?.Turnover)));
        }

        decimal? spotTurnover = !both || spotRead!.Of(FiveMinutes).Loading ? null : spotRead.Sums(FiveMinutes, Day, now)?.Turnover;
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

    // The six reads of candles of a market (design.md, decision 13); the two daily reads are kept for their day.
    private async Task<MarketCandles?> Candles(Instrument instrument, IReadSteps steps, DateTimeOffset now)
    {
        DateTimeOffset day = Floor(now, Day);
        List<Task<RecentRead<HistoryCandle>>> shorter = [.. Reads.Select(read => Within(steps, $"spot-{read.Interval.TotalMinutes}m", token => history.Candles(instrument.Id, read.Interval, now, read.Limit, token)))];
        Task<RecentRead<HistoryCandle>> year = memory.Get($"spot-days:{instrument.Id}:{day.Ticks}:year", Day, () => Within(steps, "spot-1d", token => history.Candles(instrument.Id, Day, now, YearDays, token)), read => read.Loading, CancellationToken.None);
        Task<RecentRead<HistoryCandle>> before = memory.Get($"spot-days:{instrument.Id}:{day.Ticks}:before", Day, () => Within(steps, "spot-1d-before", token => history.Candles(instrument.Id, Day, day - (Day * YearDays), YearDays, token)), read => read.Loading, CancellationToken.None);
        await Task.WhenAll([.. shorter, year, before]);
        Dictionary<TimeSpan, RecentRead<HistoryCandle>> byInterval = [];
        for (int index = 0; index < Reads.Length; index++)
        {
            byInterval[Reads[index].Interval] = await shorter[index];
        }

        byInterval[Day] = (await year).Loading || (await before).Loading
            ? RecentRead<HistoryCandle>.StillLoading
            : new RecentRead<HistoryCandle>(false, [.. (await before).Items.Concat((await year).Items).DistinctBy(candle => candle.OpenTime)]);
        return new MarketCandles(byInterval);
    }

    // The candles of a market by interval.
    private sealed class MarketCandles(Dictionary<TimeSpan, RecentRead<HistoryCandle>> reads)
    {
        public bool Loading => reads.Values.Any(read => read.Loading);

        public RecentRead<HistoryCandle> Of(TimeSpan interval)
        {
            return reads[interval];
        }

        // The sums of the period of `length` up to the last candle of `interval` closed by now and of the period before it;
        // nothing while the read loads.
        public PeriodSums? Sums(TimeSpan interval, TimeSpan length, DateTimeOffset now)
        {
            RecentRead<HistoryCandle> read = reads[interval];
            if (read.Loading)
            {
                return null;
            }

            List<ClosedCandle> candles = Closed(read.Items, interval, now);
            DateTimeOffset end = Floor(now, interval);
            (decimal turnover, decimal? net) = GetPairSpotQueryHandler.Sums(read.Items, candles, end - length, end);
            (_, decimal? earlier) = GetPairSpotQueryHandler.Sums(read.Items, candles, end - length - length, end - length);
            decimal? change = net is { } current && earlier is { } previous && previous != 0 ? (current - previous) / Math.Abs(previous) : null;
            return new PeriodSums(turnover, net, change);
        }
    }

    // The turnover of a period, its net buys and their change to the period before.
    private sealed record PeriodSums(decimal Turnover, decimal? Net, decimal? Change);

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

    // The turnover of the candles opened in [start, end) and their net buys: the turnover the buyers started less that the
    // sellers started, the turnover of a candle split by the share of its volume the buyers started, over the candles that
    // told their buy volume; empty when they hold less than 90 % of the volume (spec «Чистые покупки контракта и спота»).
    private static (decimal Turnover, decimal? Net) Sums(IReadOnlyList<HistoryCandle> read, List<ClosedCandle> candles, DateTimeOffset start, DateTimeOffset end)
    {
        var byOpen = read.DistinctBy(candle => candle.OpenTime).ToDictionary(candle => candle.OpenTime);
        decimal turnover = 0;
        decimal volume = 0;
        decimal known = 0;
        decimal net = 0;
        foreach (ClosedCandle candle in candles.Where(candle => candle.OpenTime >= start && candle.OpenTime < end && candle.Volume > 0))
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

    private static DateTimeOffset Floor(DateTimeOffset moment, TimeSpan interval)
    {
        return new DateTimeOffset(moment.UtcTicks - (moment.UtcTicks % interval.Ticks), TimeSpan.Zero);
    }

    private static int SignOf(decimal? net, decimal? turnover)
    {
        if (net is not { } value || turnover is not { } total || total <= 0 || Math.Abs(value) < total * Flat)
        {
            return 0;
        }

        return Math.Sign(value);
    }

    // A read under the limit of the page: out of time, or failed, it is still loading (review of group 11) — its cells are
    // dashes and the answer is partial, kept briefly and asked again; only the catalog fails the whole tab.
    private static async Task<RecentRead<T>> Within<T>(IReadSteps steps, string step, Func<CancellationToken, Task<RecentRead<T>>> read)
    {
        try
        {
            return await steps.Run(step, read, CancellationToken.None);
        }
        catch (Exception exception) when (exception is ReadTimedOutException or HistoryUnavailableException)
        {
            return RecentRead<T>.StillLoading;
        }
    }
}
