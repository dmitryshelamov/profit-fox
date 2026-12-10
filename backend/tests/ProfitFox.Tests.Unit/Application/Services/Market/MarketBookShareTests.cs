using System.Globalization;

using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Ports.MarketData.Feed;
using ProfitFox.Application.Services.Market;
using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.ValueObjects.Execution;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

namespace ProfitFox.Tests.Unit.Application.Services.Market;

/// <summary>
///     Change add-moex-shares, tasks 7.2 and 8.1: spec market-live-feed «Свеча таймфрейма акции» and spec market-overview
///     «Снимок акции», «Вид акции MOEX» — the minutes of a share in the book: its candles in the windows of its calendar with
///     the turnover of its history, and its snapshot in roubles without open interest and funding.
/// </summary>
public sealed class MarketBookShareTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);

    private static readonly TradingCalendar Calendar = Calendar(Monday, Monday.AddDays(7));

    private static readonly Instrument Sber = Instrument.ShareOf("sber", "SBER", new ShareTerms("uid-sber", "Сбер Банк", 10, 0.01m, ShortEnabled: true));

    [Test]
    public void The_tail_of_4h_closes_at_19_00_and_is_built_from_the_minutes_18_00_to_18_59()
    {
        MarketBook book = Book(Msk(Monday, 19, 1));
        for (int minute = 0; minute < 60; minute++)
        {
            book.Apply(Minute(Msk(Monday, 18, minute), 300 + (minute * 0.1m)));
        }

        TimeRange window = Calendar.WindowOf(Msk(Monday, 18, 30), TimeSpan.FromHours(4))!.Value;
        ClosedCandle candle = book.Candle("SBER", window)!;

        Assert.That((candle.OpenTime, candle.CloseTime), Is.EqualTo((Msk(Monday, 18), Msk(Monday, 19))));
        Assert.That(candle.Close, Is.EqualTo(300 + (59 * 0.1m) + 0.05m));
    }

    [Test]
    public void The_first_candle_of_1h_starts_with_the_minute_10_00()
    {
        MarketBook book = Book(Msk(Monday, 11, 1));
        // The feed leaves the minute of the opening auction out; the book never sees it.
        book.Apply(Minute(Msk(Monday, 10), 300));

        TimeRange window = Calendar.WindowOf(Msk(Monday, 10), TimeSpan.FromHours(1))!.Value;

        Assert.That(book.Candle("SBER", window)!.Open, Is.EqualTo(300));
        Assert.That(window.From, Is.EqualTo(Msk(Monday, 10)));
    }

    [Test]
    public void The_candle_of_1h_of_live_minutes_equals_the_one_of_the_hourly_candle_of_the_history_turnover_included()
    {
        MarketBook book = Book(Msk(Monday, 13, 1));
        List<LiveMinute> minutes = [];
        for (int minute = 0; minute < 60; minute++)
        {
            LiveMinute live = Minute(Msk(Monday, 12, minute), 300 + (minute % 7) - (minute % 3 * 0.5m), volume: 100 + minute);
            minutes.Add(live);
            book.Apply(live);
        }

        TimeRange window = Calendar.WindowOf(Msk(Monday, 12), TimeSpan.FromHours(1))!.Value;
        ClosedCandle live1h = book.Candle("SBER", window)!;
        decimal liveTurnover = book.Turnover("SBER", window.From, window.Until);
        // The service sums the same estimate of its minutes into its hourly candle.
        var hourly = new HistoryCandle(
            Msk(Monday, 12),
            Text(minutes[0].Open),
            Text(minutes.Max(minute => minute.High)),
            Text(minutes.Min(minute => minute.Low)),
            Text(minutes[^1].Close),
            Text(minutes.Sum(minute => minute.Volume)),
            Text(minutes.Sum(minute => minute.Turnover)),
            Text(minutes.Sum(minute => minute.BuyVolume!.Value)));
        HistoryCandle history = ShareCandles.Assemble(Calendar, TimeSpan.FromHours(1), window.From, window.Until, [(new SourceRead(TimeSpan.FromHours(1), window.From, window.Until), new HistoryRead<HistoryCandle>([window], [hourly]))]).Items.Single();

        Assert.That(live1h, Is.EqualTo(history.ToClosedCandle(TimeSpan.FromHours(1))));
        Assert.That(liveTurnover, Is.EqualTo(decimal.Parse(history.Turnover!, CultureInfo.InvariantCulture)));
    }

    [Test]
    public void The_price_of_a_share_is_the_close_of_its_last_minute_in_roubles_without_open_interest_and_funding()
    {
        MarketBook book = Book(Msk(Monday, 12, 1));
        book.Apply(Minute(Msk(Monday, 12), 301.40m));

        MarketPair snapshot = book.Snapshot("SBER")!;

        Assert.That(snapshot.Price, Is.EqualTo(301.45m));
        Assert.That((snapshot.Exchange, snapshot.Currency, snapshot.Kind), Is.EqualTo((Exchange.TInvest, "RUB", InstrumentKind.Moex)));
        Assert.That((snapshot.OpenInterest, snapshot.OpenInterestUsdt, snapshot.FundingRate, snapshot.NextFunding), Is.EqualTo(((decimal?)null, (decimal?)null, (decimal?)null, (DateTimeOffset?)null)));
        Assert.That(snapshot.Share, Is.EqualTo(Sber.Share));
    }

    [Test]
    public void The_change_of_an_hour_at_10_05_is_against_the_close_of_18_59_of_the_day_before()
    {
        MarketBook book = Book(Msk(Monday.AddDays(1), 10, 6));
        book.Apply(Minute(Msk(Monday, 18, 59), 299.95m));
        book.Apply(Minute(Msk(Monday.AddDays(1), 10, 5), 296.95m));

        Assert.That(book.Snapshot("SBER")!.Change1h, Is.EqualTo(297m / 300m - 1));
    }

    // Second round, finding 5: on Monday the minute a window ago is Friday's last one, older than the 25 hours of the book.
    [Test]
    public void On_Monday_at_10_05_the_changes_are_against_the_close_of_Friday_and_the_turnover_is_that_of_Monday()
    {
        DateOnly friday = Monday.AddDays(-3);
        MarketBook book = Book(Msk(Monday, 10, 6));
        book.Apply(Minute(Msk(friday, 14), 289.95m));
        book.Apply(Minute(Msk(friday, 18, 59), 299.95m));
        book.Apply(Minute(Msk(Monday, 10), 297.95m, volume: 20));
        book.Apply(Minute(Msk(Monday, 10, 5), 296.95m));

        MarketPair snapshot = book.Snapshot("SBER")!;

        Assert.That((snapshot.Change1h, snapshot.Change4h, snapshot.Change24h), Is.EqualTo(((decimal?)(297m / 300m - 1), (decimal?)(297m / 300m - 1), (decimal?)(297m / 300m - 1))));
        Assert.That(snapshot.Turnover24h, Is.EqualTo(Minute(Msk(Monday, 10), 297.95m, volume: 20).Turnover + Minute(Msk(Monday, 10, 5), 296.95m).Turnover), "the minutes of the last 24 hours: Monday's");
    }

    [Test]
    public void On_Monday_at_13_30_the_change_of_4_hours_is_against_the_close_of_Friday()
    {
        DateOnly friday = Monday.AddDays(-3);
        MarketBook book = Book(Msk(Monday, 13, 31));
        book.Apply(Minute(Msk(friday, 18, 59), 299.95m));
        book.Apply(Minute(Msk(Monday, 10), 309.95m));
        book.Apply(Minute(Msk(Monday, 13, 30), 329.95m));

        MarketPair snapshot = book.Snapshot("SBER")!;

        Assert.That(snapshot.Change4h, Is.EqualTo(330m / 300m - 1));
        Assert.That(snapshot.Change1h, Is.EqualTo(330m / 310m - 1), "an hour ago is Monday's 10:00");
    }

    [Test]
    public void On_the_first_day_after_the_holidays_the_change_of_24_hours_is_against_the_last_close_before_them()
    {
        // Thursday is the last day before the holidays; the trading comes back on Tuesday.
        DateOnly thursday = Monday.AddDays(-4);
        DateOnly tuesday = Monday.AddDays(1);
        MarketBook book = Book(Msk(tuesday, 12, 1));
        book.Apply(Minute(Msk(thursday, 17), 279.95m));
        book.Apply(Minute(Msk(thursday, 18, 59), 299.95m));
        book.Apply(Minute(Msk(tuesday, 12), 314.95m));

        Assert.That(book.Snapshot("SBER")!.Change24h, Is.EqualTo(315m / 300m - 1));
    }

    [Test]
    public void The_close_before_a_window_is_the_last_minute_not_later_than_the_moment()
    {
        // Monday's session has a minute only at 18:00; at 10:05 on Tuesday a day ago is Monday 10:05 — before it, Friday's close.
        DateOnly friday = Monday.AddDays(-3);
        DateOnly tuesday = Monday.AddDays(1);
        MarketBook book = Book(Msk(tuesday, 10, 6));
        book.Apply(Minute(Msk(friday, 18, 59), 299.95m));
        book.Apply(Minute(Msk(Monday, 18), 319.95m));
        book.Apply(Minute(Msk(tuesday, 10, 5), 329.95m));

        MarketPair snapshot = book.Snapshot("SBER")!;

        Assert.That(snapshot.Change24h, Is.EqualTo(330m / 300m - 1), "not Monday's 18:00, which is after the moment");
        Assert.That(snapshot.Change1h, Is.EqualTo(330m / 320m - 1));
    }

    [Test]
    public void At_02_00_the_price_is_the_close_of_the_last_minute_of_the_session_before()
    {
        MarketBook book = Book(Msk(Monday.AddDays(1), 2));
        book.Apply(Minute(Msk(Monday, 18, 59), 299.95m));

        Assert.That(book.Snapshot("SBER")!.Price, Is.EqualTo(300m));
    }

    [Test]
    public void A_contract_of_Bybit_on_a_share_is_a_stock_of_Bybit_and_not_a_share_of_MOEX()
    {
        MarketBook book = Book(Msk(Monday, 12, 1));
        book.Apply(new MarketPairs([new Instrument("tsla", "TSLAUSDT", InstrumentKind.Stock)]) { Shares = [Sber] });
        book.Apply(new LiveMinute("TSLAUSDT", Msk(Monday, 12), 400, 401, 399, 400, 1, 400));

        Assert.That(book.Snapshot("TSLAUSDT")!.Kind, Is.EqualTo(InstrumentKind.Stock));
        Assert.That(book.Snapshot("TSLAUSDT")!.Exchange, Is.EqualTo(Exchange.Bybit));
    }

    [Test]
    public void A_hole_of_the_feed_of_shares_and_their_minutes_move_no_clock_of_the_pairs()
    {
        MarketBook book = Book(Msk(Monday, 12, 1));
        book.Apply(new LiveMinute("BTCUSDT", Msk(Monday, 11, 50), 1, 1, 1, 1, 1, 1));
        book.Apply(Minute(Msk(Monday, 12), 300));
        book.Apply(new FeedGap(FeedNames.ShareMinutes, Msk(Monday, 9), Msk(Monday, 12)));

        Assert.That(book.LastMinute, Is.EqualTo(Msk(Monday, 11, 50)));
        Assert.That(book.CoveredFrom, Is.EqualTo(Msk(Monday, 11, 50)));
    }

    // Third round, finding N5: the close of the session before, read from history after a restart the feed brings no minute
    // of that session for.
    [Test]
    public void A_close_read_from_history_is_the_price_of_a_share_without_a_minute_and_makes_up_no_change_and_no_turnover()
    {
        DateOnly friday = Monday.AddDays(-3);
        MarketBook book = Book(Msk(Monday.AddDays(-1), 13));

        book.Seed("SBER", Msk(friday, 18, 59), 300m);

        MarketPair snapshot = book.Snapshot("SBER")!;
        Assert.That(snapshot.Price, Is.EqualTo(300m));
        Assert.That((snapshot.Change1h, snapshot.Change4h, snapshot.Change24h, snapshot.Turnover24h), Is.EqualTo(((decimal?)null, (decimal?)null, (decimal?)null, (decimal?)null)));
        Assert.That(book.Candle("SBER", TimeSpan.FromHours(1), Msk(friday, 18)), Is.Null, "the close read is no minute with trades");
        Assert.That(book.LastMinute, Is.Null, "and moves no clock of the pairs");
    }

    [Test]
    public void After_a_restart_on_Sunday_the_changes_of_Monday_10_00_are_against_the_close_of_Friday_read_from_history()
    {
        DateOnly friday = Monday.AddDays(-3);
        MarketBook book = Book(Msk(Monday, 10, 1));
        book.Seed("SBER", Msk(friday, 18, 59), 300m);

        book.Apply(Minute(Msk(Monday, 10), 296.95m, volume: 20));

        MarketPair snapshot = book.Snapshot("SBER")!;
        Assert.That((snapshot.Change1h, snapshot.Change4h, snapshot.Change24h), Is.EqualTo(((decimal?)(297m / 300m - 1), (decimal?)(297m / 300m - 1), (decimal?)(297m / 300m - 1))));
        Assert.That(snapshot.Turnover24h, Is.EqualTo(Minute(Msk(Monday, 10), 296.95m, volume: 20).Turnover));
    }

    [Test]
    public void A_close_read_after_the_minutes_of_Monday_came_is_still_the_close_of_Friday()
    {
        DateOnly friday = Monday.AddDays(-3);
        MarketBook book = Book(Msk(Monday, 12, 1));
        book.Apply(Minute(Msk(Monday, 10), 298.95m));
        book.Apply(Minute(Msk(Monday, 12), 296.95m));

        book.Seed("SBER", Msk(friday, 18, 59), 300m);

        MarketPair snapshot = book.Snapshot("SBER")!;
        Assert.That(snapshot.Price, Is.EqualTo(297m), "the last minute of the feed is the price");
        Assert.That((snapshot.Change4h, snapshot.Change24h), Is.EqualTo(((decimal?)(297m / 300m - 1), (decimal?)(297m / 300m - 1))));
        Assert.That(snapshot.Change1h, Is.EqualTo(297m / 299m - 1), "an hour ago the feed has its own minute");
    }

    [Test]
    public void A_close_read_from_history_does_not_replace_a_minute_the_feed_told()
    {
        DateOnly friday = Monday.AddDays(-3);
        MarketBook book = Book(Msk(Monday, 10, 1));
        book.Apply(Minute(Msk(friday, 18, 59), 299.95m));
        book.Apply(Minute(Msk(Monday, 10), 296.95m));

        book.Seed("SBER", Msk(friday, 18, 59), 250m);
        book.Seed("SBER", Msk(friday, 18, 30), 250m);

        Assert.That(book.Snapshot("SBER")!.Change24h, Is.EqualTo(297m / 300m - 1));
    }

    [Test]
    public void The_book_tells_whether_it_holds_a_minute_of_a_session()
    {
        DateOnly friday = Monday.AddDays(-3);
        MarketBook book = Book(Msk(Monday, 10, 1));
        bool empty = book.HoldsMinute("SBER", Msk(friday, 10), Msk(friday, 19));
        book.Apply(Minute(Msk(friday, 14), 299.95m));
        book.Apply(Minute(Msk(Monday, 10), 296.95m));

        Assert.That(empty, Is.False);
        Assert.That(book.HoldsMinute("SBER", Msk(friday, 10), Msk(friday, 19)), Is.True, "older than the 25 hours of the minutes, kept as the last minute of its day");
        Assert.That(book.HoldsMinute("SBER", Msk(friday.AddDays(-1), 10), Msk(friday.AddDays(-1), 19)), Is.False);
        Assert.That(book.HoldsMinute("SBER", Msk(Monday, 10), Msk(Monday, 19)), Is.True);
        Assert.That(book.HoldsMinute("GAZP", Msk(Monday, 10), Msk(Monday, 19)), Is.False);
    }

    [Test]
    public void A_close_of_a_symbol_that_is_no_share_is_not_taken()
    {
        MarketBook book = Book(Msk(Monday, 10, 1));

        book.Seed("BTCUSDT", Msk(Monday, 9), 100m);
        book.Seed("NOSUCH", Msk(Monday, 9), 100m);

        Assert.That(book.Snapshot("BTCUSDT"), Is.Null);
        Assert.That(book.Symbols, Is.Empty);
    }

    /// <summary>
    ///     Change add-pair-window-stats, task 1.2: spec pair-windows «Окна акции» — «Окно через ночь»: at 11:00 the window of 4
    ///     hours counts its change from the close of the session before, 300.00, and its turnover from the minutes of 10:00 on;
    ///     a share has no open interest and no funding in any window.
    /// </summary>
    [Test]
    public void The_window_of_4_hours_at_11_00_is_against_the_close_of_the_session_before_with_the_turnover_of_today()
    {
        DateOnly tuesday = Monday.AddDays(1);
        MarketBook book = Book(Msk(tuesday, 11));
        book.Apply(Minute(Msk(Monday, 18, 59), 299.95m, volume: 1_000));
        List<LiveMinute> today = [];
        for (int minute = 0; minute < 60; minute++)
        {
            LiveMinute live = Minute(Msk(tuesday, 10, minute), 309.95m, volume: 10 + minute);
            today.Add(live);
            book.Apply(live);
        }

        MarketPair snapshot = book.Snapshot("SBER")!;
        PairWindow window = snapshot.Windows.Single(item => item.Minutes == 240);

        Assert.That(window.Change, Is.EqualTo(310m / 300m - 1));
        Assert.That((window.Turnover, window.Volume, window.BuyShare), Is.EqualTo(((decimal?)today.Sum(minute => minute.Turnover), (decimal?)today.Sum(minute => minute.Volume), (decimal?)(4m * 60 / today.Sum(minute => minute.Volume)))));
        // Change redesign-pair-page, task 4.3: no window of a share has a status.
        Assert.That(snapshot.Windows.Select(item => (item.OpenInterestChange, item.FundingSum, item.Status)), Is.All.EqualTo(((decimal?)null, (decimal?)null, (PairStatus?)null)));
        PairWindow Of(int minutes) => snapshot.Windows.Single(item => item.Minutes == minutes);
        Assert.That(
            (snapshot.Change1h, snapshot.Change4h, snapshot.Change24h, snapshot.Turnover24h),
            Is.EqualTo((Of(60).Change, Of(240).Change, Of(1440).Change, Of(1440).Turnover)));
    }

    private static MarketBook Book(DateTimeOffset now)
    {
        var book = new MarketBook(new FakeTimeProvider(now), TimeSpan.FromSeconds(15));
        book.Apply(new MarketPairs([new Instrument("btc", "BTCUSDT")]) { Shares = [Sber] });
        return book;
    }

    // A minute of SBER at the price: high 0.5 above, low 0.5 below, close 0.05 above; the turnover is the estimate of the
    // service, volume × (high + low + close) / 3.
    private static LiveMinute Minute(DateTimeOffset at, decimal price, decimal volume = 10)
    {
        decimal high = price + 0.5m;
        decimal low = price - 0.5m;
        decimal close = price + 0.05m;
        return new LiveMinute("SBER", at, price, high, low, close, volume, volume * (high + low + close) / 3, BuyVolume: 4);
    }

    private static string Text(decimal value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }
}
