using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.Execution;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The key levels and «Индикаторы сейчас» of a pair (change redesign-pair-page, design.md, decision 9) from three reads:
///     721 closed candles of <c>1h</c> (30 days and the hour whose close the change of 30 days counts from), 500 of
///     <c>1d</c> and the daily points of open interest of a year; for <c>BTCUSDT</c> the same <c>1h</c> and <c>1d</c>, kept
///     for all pairs within the hour. The answer of a pair is kept 5 minutes (decision 6); one that still loads, or that
///     lacks the open interest or <c>BTCUSDT</c>, 5 seconds. A share of MOEX reads its candles by its calendar and has no
///     open interest and nothing against <c>BTCUSDT</c>.
/// </summary>
internal sealed class GetPairIndicatorsQueryHandler(
    ChartPairs pairs,
    IRecentHistory history,
    TimeProvider time,
    AnswerMemory memory,
    PageReads? reads = null,
    ITradingCalendarProvider? calendars = null) : IRequestHandler<GetPairIndicatorsQuery, PairIndicatorsInternal?>
{
    /// <summary>
    ///     How long the answer of a pair and the candles of <c>BTCUSDT</c> are kept.
    /// </summary>
    public static readonly TimeSpan Keep = TimeSpan.FromMinutes(5);

    private const string Btc = "BTCUSDT";
    // 30 days of closed hours and the one before them, whose close the change of 30 days counts from.
    private const int Hours = 721;
    private const int Days = 500;
    private const int InterestDays = 366;

    // The trading days of a year of a share.
    private const int ShareYear = 252;
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    private static readonly PairIndicatorsInternal StillLoading = new PairIndicatorsInternal(true, null, [], [], null, null, null, null, null, null);

    /// <exception cref="HistoryUnavailableException">The service did not answer.</exception>
    public async Task<PairIndicatorsInternal?> Handle(GetPairIndicatorsQuery request, CancellationToken cancellationToken)
    {
        if (await pairs.Find(request.Symbol, cancellationToken) is not { } pair)
        {
            return null;
        }

        // An answer short of the open interest or of BTCUSDT is kept as briefly as a failure, so that what it lacks comes at
        // the next renewal (review of group 8).
        return await memory.Get($"indicators:{pair.Id}", Keep, () => Read(pair, request.Symbol), answer => answer.Loading || answer.Partial, cancellationToken);
    }

    private async Task<PairIndicatorsInternal> Read(Instrument pair, string symbol)
    {
        DateTimeOffset now = time.GetUtcNow();
        IReadSteps steps = (reads ?? new PageReads(time)).Of(symbol);
        bool share = pair.Exchange == Exchange.TInvest;
        (IReadOnlyList<ClosedCandle> Hours, IReadOnlyList<ClosedCandle> Days)? candles = share ? await ShareCandles(pair, steps, now) : await Candles(pair, steps, now);
        if (candles is not { } read || read.Hours.Count == 0)
        {
            return candles is null ? StillLoading : new PairIndicatorsInternal(false, null, [], [], null, null, null, null, null, null);
        }

        // The levels and the indicators come with the candles of the pair alone (review of group 8): the open interest of
        // the year and the candles of BTCUSDT that still load or failed leave out only their lines.
        IReadOnlyList<OpenInterestPoint>? interest = null;
        (IReadOnlyList<ClosedCandle> Hours, IReadOnlyList<ClosedCandle> Days)? btc = null;
        bool partial = false;
        if (!share)
        {
            interest = await Interest(pair, steps, now);
            partial |= interest is null;
            if (symbol != Btc)
            {
                btc = await Bitcoin(steps, now);
                partial |= btc is null;
            }
        }

        decimal price = read.Hours[^1].Close;
        IReadOnlyList<decimal> dayCloses = [.. read.Days.Select(candle => candle.Close)];
        decimal? sma50 = IndicatorsNow.Sma(dayCloses, 50);
        decimal? sma200 = IndicatorsNow.Sma(dayCloses, 200);
        AgainstBtcInternal? against = null;
        if (btc is { Hours.Count: > 0 } bitcoin)
        {
            (decimal? correlation, decimal? beta) = IndicatorsNow.AgainstBtc(read.Hours, bitcoin.Hours);
            against = new AgainstBtcInternal(
                IndicatorsNow.ChangeAgainst(read.Hours, bitcoin.Hours, 7 * Day),
                IndicatorsNow.ChangeAgainst(read.Hours, bitcoin.Hours, 30 * Day),
                correlation,
                beta);
        }

        return new PairIndicatorsInternal(
            Loading: false,
            price,
            IndicatorsNow.Levels(read.Hours, price, read.Days.Count > 0 ? read.Days[0].OpenTime : null),
            [
                new RsiNowInternal("1h", IndicatorsNow.Rsi(Closes(read.Hours))),
                new RsiNowInternal("4h", IndicatorsNow.Rsi(Closes(IndicatorsNow.FourHours(read.Hours)))),
                new RsiNowInternal("1d", IndicatorsNow.Rsi(dayCloses)),
                new RsiNowInternal("1w", IndicatorsNow.Rsi(Closes(IndicatorsNow.Weeks(read.Days))))
            ],
            Average(sma50, price),
            Average(sma200, price),
            IndicatorsNow.Order(price, sma50, sma200),
            against,
            // A share has trading days only: a year of 252 (review of group 11).
            IndicatorsNow.Volatility(read.Days, share ? ShareYear : 365),
            interest is null ? null : IndicatorsNow.InterestPlace(interest))
        {
            Partial = partial,
            RsiPlace = IndicatorsNow.Place(IndicatorsNow.RsiSeries(dayCloses), share ? ShareYear : 365),
            BtcVolatility = btc is { } days ? IndicatorsNow.Volatility(days.Days) : null,
            YearDays = share ? ShareYear : 365
        };
    }

    // The closed candles of 1h and 1d of a pair; null while the service loads them.
    private async Task<(IReadOnlyList<ClosedCandle> Hours, IReadOnlyList<ClosedCandle> Days)?> Candles(Instrument pair, IReadSteps steps, DateTimeOffset now)
    {
        Task<RecentRead<HistoryCandle>> hours = Within(steps, "indicators-1h", token => history.Candles(pair.Id, Hour, now, Hours, token));
        Task<RecentRead<HistoryCandle>> days = Within(steps, "indicators-1d", token => history.Candles(pair.Id, Day, now, Days, token));
        await Task.WhenAll(hours, days);
        return Closed(await hours, await days, now);
    }

    // The candles of a share in the windows of its calendar, only those closed by now.
    private async Task<(IReadOnlyList<ClosedCandle> Hours, IReadOnlyList<ClosedCandle> Days)?> ShareCandles(Instrument share, IReadSteps steps, DateTimeOffset now)
    {
        if (calendars is null)
        {
            return null;
        }

        // The calendar under the limit of the page (closing review of group 11): one that hangs or fails gives an answer that
        // loads, as the other reads of the indicators.
        TradingCalendar calendar;
        try
        {
            calendar = await steps.Run("indicators-calendar", async token => await calendars.Get(Exchange.TInvest, token), CancellationToken.None);
        }
        catch (Exception exception) when (exception is ReadTimedOutException or HistoryUnavailableException)
        {
            return null;
        }

        Task<RecentRead<HistoryCandle>> hours = Within(steps, "indicators-1h", token => history.ShareCandles(share.Id, calendar, Hour, now, Hours, token));
        Task<RecentRead<HistoryCandle>> days = Within(steps, "indicators-1d", token => history.ShareCandles(share.Id, calendar, Day, now, Days, token));
        await Task.WhenAll(hours, days);
        return Closed(await hours, await days, now);
    }

    // The daily points of open interest of a year, each attempt of the read under the limit of the page; null while the
    // service loads them, when it fails or out of time.
    private async Task<IReadOnlyList<OpenInterestPoint>?> Interest(Instrument pair, IReadSteps steps, DateTimeOffset now)
    {
        try
        {
            RecentRead<OpenInterestPoint> points = await history.OpenInterestPoints(pair.Id, Day, now + Day, InterestDays, CancellationToken.None, steps);
            return points.Loading ? null : points.Items;
        }
        catch (Exception failure) when (failure is HistoryUnavailableException or ReadTimedOutException)
        {
            return null;
        }
    }

    // The candles of BTCUSDT shared by all pairs for the current hour; null while the service loads them, when it fails or
    // out of time.
    private async Task<(IReadOnlyList<ClosedCandle> Hours, IReadOnlyList<ClosedCandle> Days)?> Bitcoin(IReadSteps steps, DateTimeOffset now)
    {
        var hour = new DateTimeOffset(now.UtcTicks - (now.UtcTicks % Hour.Ticks), TimeSpan.Zero);
        try
        {
            return await memory.Get($"indicators-btc-candles:{hour.ToUnixTimeSeconds()}", Keep, () => BtcCandles(steps, now), answer => answer is null, CancellationToken.None);
        }
        catch (Exception failure) when (failure is HistoryUnavailableException or ReadTimedOutException)
        {
            return null;
        }
    }

    // The candles of BTCUSDT for all pairs; null while the service loads them, none when it is not in the set.
    private async Task<(IReadOnlyList<ClosedCandle> Hours, IReadOnlyList<ClosedCandle> Days)?> BtcCandles(IReadSteps steps, DateTimeOffset now)
    {
        if (await pairs.Find(Btc, CancellationToken.None) is not { } bitcoin)
        {
            return ([], []);
        }

        return await Candles(bitcoin, steps, now);
    }

    private static (IReadOnlyList<ClosedCandle> Hours, IReadOnlyList<ClosedCandle> Days)? Closed(RecentRead<HistoryCandle> hours, RecentRead<HistoryCandle> days, DateTimeOffset now)
    {
        if (hours.Loading || days.Loading)
        {
            return null;
        }

        return (Of(hours.Items, Hour, now), Of(days.Items, Day, now));
    }

    // The closed candles with trades, oldest first.
    private static List<ClosedCandle> Of(IEnumerable<HistoryCandle> candles, TimeSpan interval, DateTimeOffset now)
    {
        return [.. candles.Where(candle => candle.HasTrades).Select(candle => candle.ToClosedCandle(interval)).Where(candle => candle.CloseTime <= now).OrderBy(candle => candle.OpenTime)];
    }

    private static List<decimal> Closes(IEnumerable<ClosedCandle> candles)
    {
        return [.. candles.Select(candle => candle.Close)];
    }

    private static AverageInternal? Average(decimal? value, decimal price)
    {
        return value is { } average && average > 0 ? new AverageInternal(average, (price / average) - 1) : null;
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
