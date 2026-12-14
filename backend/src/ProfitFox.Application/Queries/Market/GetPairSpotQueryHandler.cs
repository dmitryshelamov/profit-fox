using System.Globalization;

using MediatR;

using Microsoft.Extensions.Logging;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.Services.MarketData;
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
    ILogger<GetPairSpotQueryHandler>? logger = null,
    IPairOrderBook? book = null) : IRequestHandler<GetPairSpotQuery, PairSpotInternal?>
{
    /// <summary>
    ///     How long the answer of a pair is kept.
    /// </summary>
    public static readonly TimeSpan Keep = TimeSpan.FromSeconds(60);

    /// <summary>
    ///     How long the books of the spot and of the contract are kept (change add-pair-order-book, design.md, decision 6).
    /// </summary>
    public static readonly TimeSpan BooksKeep = TimeSpan.FromSeconds(15);

    /// <summary>
    ///     How long the catalog read is kept for all pairs.
    /// </summary>
    public static readonly TimeSpan CatalogKeep = TimeSpan.FromMinutes(5);

    private const decimal BuyCover = 0.9m;

    // The share of the length of a period its candles cover at least (review of group 11).
    private const double Cover = 0.9;
    private const decimal Flat = 0.01m;
    private const decimal SamePrice = 0.2m;

    // The days of a year, read twice: the year and the year before it.
    private const int YearDays = 365;

    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan FourHours = TimeSpan.FromHours(4);
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    // How long a read of candles that came is kept on its own (review of group 11).
    private static readonly TimeSpan ReadKeep = TimeSpan.FromSeconds(60);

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

        // The books go beside the rest of the answer, in a step of their own and kept 15 seconds (change add-pair-order-book,
        // design.md, decision 6): their failure or their time gives nulls and never the failure of the answer.
        Task<SpotBooks> books = book is null
            ? Task.FromResult(SpotBooks.None)
            : memory.Get($"spot-books:{pair.Id}", BooksKeep, () => Books(book, pair, request.Symbol), answer => answer.Failed, cancellationToken);
        PairSpotInternal spot = await memory.Get($"spot:{pair.Id}", Keep, () => Read(pair, request.Symbol), answer => answer.Loading, cancellationToken);
        return spot with { Books = await books };
    }

    // The books of the contract and of its spot pair now, at once; each that fails or runs out of its step is null.
    private async Task<SpotBooks> Books(IPairOrderBook source, Instrument pair, string symbol)
    {
        IReadSteps steps = (reads ?? new PageReads(time)).Of(symbol);
        Instrument? spot = null;
        bool failed = false;
        try
        {
            spot = (await memory.Get("spot-catalog", CatalogKeep, () => Catalog(steps), null, CancellationToken.None)).Of(symbol)?.Spot;
        }
        catch (HistoryUnavailableException)
        {
            failed = true;
        }

        async Task<OrderBookNow?> Now(Instrument instrument)
        {
            try
            {
                return await steps.Run("spot-books", token => source.Now(instrument.Id, token), CancellationToken.None);
            }
            catch (Exception exception) when (exception is ReadTimedOutException or HistoryUnavailableException or OperationCanceledException)
            {
                failed = true;
                return null;
            }
        }

        Task<OrderBookNow?> contractBook = Now(pair);
        Task<OrderBookNow?> spotBook = spot is null ? Task.FromResult<OrderBookNow?>(null) : Now(spot);
        (decimal? spread, decimal? depth, decimal? reach) contract = Book(await contractBook);
        (decimal? spread, decimal? depth, decimal? reach) spotSide = Book(await spotBook);
        return new SpotBooks(spotSide.spread, spotSide.depth, spotSide.reach, contract.spread, contract.depth, contract.reach) { Failed = failed };
    }

    // The spread, the depth of 1 % and the reach of a book: the depth null and the reach told when the book does not reach
    // the band on a side.
    private static (decimal? Spread, decimal? Depth, decimal? Reach) Book(OrderBookNow? now)
    {
        if (now is null || OrderBookTabs.BandOf(now, 1m) is not { } band)
        {
            return (null, null, null);
        }

        return (now.Spread, band.Bid is { } bid && band.Ask is { } ask ? bid + ask : null, band.Reach);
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

    // The six reads of candles of a market (design.md, decision 13; review of group 11): each read that came is kept on its
    // own 60 seconds, so that a partial answer asks again only the one that did not; the two daily reads are kept as the
    // totals counted from them — not as candles — to the end of the UTC day, those of its first 2 minutes 60 seconds.
    private async Task<MarketCandles?> Candles(Instrument instrument, IReadSteps steps, DateTimeOffset now)
    {
        DateTimeOffset day = Floor(now, Day);
        TimeSpan dayKeep = now - day < TimeSpan.FromMinutes(2) ? ReadKeep : day + Day - now;
        List<Task<RecentRead<HistoryCandle>>> shorter =
        [
            .. Reads.Select(read => memory.Get(
                // Kept no longer than its last candle is the last closed one: a read of a minute before would end a period of
                // now a minute short (closing review of group 11).
                $"spot-read:{instrument.Id}:{read.Interval.Ticks}:{Floor(now, read.Interval).Ticks}",
                ReadKeep,
                () => Within(steps, $"spot-{read.Interval.TotalMinutes}m", token => history.Candles(instrument.Id, read.Interval, now, read.Limit, token)),
                candles => candles.Loading,
                CancellationToken.None))
        ];
        Task<DayTotals?> year = memory.Get(
            $"spot-days:{instrument.Id}:{day.Ticks}:year",
            dayKeep,
            async () => DayTotals.Of(await Within(steps, "spot-1d", token => history.Candles(instrument.Id, Day, now, YearDays, token)), now, [(90, 0), (90, 90), (365, 0)]),
            totals => totals is null,
            CancellationToken.None);
        Task<DayTotals?> before = memory.Get(
            $"spot-days:{instrument.Id}:{day.Ticks}:before",
            dayKeep,
            async () => DayTotals.Of(await Within(steps, "spot-1d-before", token => history.Candles(instrument.Id, Day, day - (Day * YearDays), YearDays, token)), now, [(365, 365)]),
            totals => totals is null,
            CancellationToken.None);
        await Task.WhenAll([.. shorter, year, before]);
        Dictionary<TimeSpan, RecentRead<HistoryCandle>> byInterval = [];
        for (int index = 0; index < Reads.Length; index++)
        {
            byInterval[Reads[index].Interval] = await shorter[index];
        }

        return new MarketCandles(byInterval, await year, await before);
    }

    // The candles of a market by interval below a day, and the totals of its days: those of the year read and of the year
    // before it, null while they load.
    private sealed class MarketCandles(Dictionary<TimeSpan, RecentRead<HistoryCandle>> reads, DayTotals? year, DayTotals? before)
    {
        public bool Loading => reads.Values.Any(read => read.Loading) || year is null || before is null;

        public RecentRead<HistoryCandle> Of(TimeSpan interval)
        {
            return reads[interval];
        }

        // The sums of the period of `length` up to the last candle of `interval` closed by now and of the period before it;
        // nothing while the read loads.
        public PeriodSums? Sums(TimeSpan interval, TimeSpan length, DateTimeOffset now)
        {
            int days = (int)(length / Day);
            if (interval == Day)
            {
                Totals? current = year?.Of(days, 0);
                Totals? earlier = days == YearDays ? before?.Of(days, days) : year?.Of(days, days);
                return current is { } totals ? PeriodSums.Of(totals, earlier, length) : null;
            }

            RecentRead<HistoryCandle> read = reads[interval];
            if (read.Loading)
            {
                return null;
            }

            DateTimeOffset end = Floor(now, interval);
            return PeriodSums.Of(Totals.Of(read, interval, end - length, end, now), Totals.Of(read, interval, end - length - length, end - length, now), length);
        }
    }

    // The totals of periods of whole days counted from a daily read, by their length and their days back from today; null
    // while the read loads (review of group 11: a record of a few hundred bytes, not the candles).
    private sealed class DayTotals(Dictionary<(int Days, int Back), Totals> totals)
    {
        public static DayTotals? Of(RecentRead<HistoryCandle> read, DateTimeOffset now, IReadOnlyList<(int Days, int Back)> periods)
        {
            if (read.Loading)
            {
                return null;
            }

            DateTimeOffset day = Floor(now, Day);
            return new DayTotals(periods.ToDictionary(period => period, period => Totals.Of(read, Day, day - (Day * (period.Back + period.Days)), day - (Day * period.Back), now)));
        }

        public Totals? Of(int days, int back)
        {
            return totals.TryGetValue((days, back), out Totals found) ? found : null;
        }
    }

    // The totals of the candles of a read opened in [start, end): the turnover, the volume, the volume whose buys are known
    // (the sided volume of the service),
    // the net buys and the time the candles cover — what the service says it covers from the first candle of the read on, or
    // the candles there are without it.
    private readonly record struct Totals(decimal Turnover, decimal Volume, decimal Known, decimal Net, TimeSpan Covered)
    {
        public static Totals Of(RecentRead<HistoryCandle> read, TimeSpan interval, DateTimeOffset start, DateTimeOffset end, DateTimeOffset now)
        {
            decimal turnover = 0;
            decimal volume = 0;
            decimal known = 0;
            decimal net = 0;
            List<HistoryCandle> inside = [.. read.Items.DistinctBy(candle => candle.OpenTime).Where(candle => candle.OpenTime >= start && candle.OpenTime < end)];
            foreach (HistoryCandle told in inside)
            {
                var candle = told.ToClosedCandle(interval);
                if (candle.CloseTime > now || candle.Volume <= 0)
                {
                    continue;
                }

                decimal candleTurnover = told.Turnover is { } text ? decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) : candle.Volume * candle.Close;
                turnover += candleTurnover;
                volume += candle.Volume;

                // The part of the candle whose buys are known — the minutes the service knows them for (market-data v24) —
                // at the average price of the candle, not scaled up to the whole candle; a service older than v24 tells
                // no part, and the net buys stay empty rather than zero (change redesign-pair-page, group 12).
                if (Number(told.SidedVolume) is { } sided && Number(told.SidedBuyVolume) is { } bought && sided > 0)
                {
                    known += sided;
                    // The average price times twice the known buys less the known volume, written by shares so a
                    // candle known whole counts exactly as before.
                    net += candleTurnover * (sided / candle.Volume) * ((2 * bought / sided) - 1);
                }
            }

            // The service tells as covered the whole window it synced, from before the listing of a young pair (CLEARUSDT on
            // 2026-12-10: 20 daily candles, a year covered): the coverage starts no earlier than the first candle of the read.
            DateTimeOffset? listed = read.Items.Count == 0 ? null : read.Items.Min(candle => candle.OpenTime);
            DateTimeOffset from = listed is { } first ? Max(start, first) : end;
            TimeSpan covered = read.Coverage is { } ranges
                ? ranges.Aggregate(TimeSpan.Zero, (sum, range) => sum + Max(TimeSpan.Zero, Min(range.Until, end) - Max(range.From, from)))
                : interval * inside.Count;
            return new Totals(turnover, volume, known, net, covered);
        }

        private static decimal? Number(string? text)
        {
            return text is null ? null : decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        // The net buys when the candles cover 90 % of the length and the buys are known for 90 % of the volume (spec
        // «Покрытие периода»); none otherwise.
        public decimal? NetOf(TimeSpan length)
        {
            return Volume > 0 && Known >= Volume * BuyCover && Covered.Ticks >= length.Ticks * Cover ? Net : null;
        }
    }

    // The turnover of a period, its net buys and their change to the period before: none when the period before is empty
    // or under 1 % of its turnover by its size (spec «Изменение чистых покупок»).
    private sealed record PeriodSums(decimal Turnover, decimal? Net, decimal? Change)
    {
        public static PeriodSums Of(Totals current, Totals? earlier, TimeSpan length)
        {
            decimal? net = current.NetOf(length);
            decimal? previous = earlier?.NetOf(length);
            bool flat = previous is not { } value || earlier is not { } before || Math.Abs(value) < before.Turnover * Flat || value == 0;
            return new PeriodSums(current.Turnover, net, net is { } now && !flat ? (now - previous!.Value) / Math.Abs(previous.Value) : null);
        }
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

    private static TimeSpan Max(TimeSpan first, TimeSpan second)
    {
        return first > second ? first : second;
    }

    private static DateTimeOffset Max(DateTimeOffset first, DateTimeOffset second)
    {
        return first > second ? first : second;
    }

    private static DateTimeOffset Min(DateTimeOffset first, DateTimeOffset second)
    {
        return first < second ? first : second;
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
