using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Ports.MarketData.Feed;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.Execution;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Tests.Unit.Application.Services.Market;

/// <summary>
///     Change add-ideas-and-market, task 5.5: spec market-live-feed «Свеча таймфрейма из минут», «Момент закрытия свечи»,
///     «Поздняя минута», «Догон после разрыва» («Свеча пришла дважды») and spec market-overview «Снимок рынка».
/// </summary>
public sealed class MarketBookTests
{
    private static readonly DateTimeOffset Ten = new DateTimeOffset(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);

    [Test]
    public void A_candle_of_5m_is_built_from_five_minutes()
    {
        MarketBook book = Book(Ten.AddMinutes(6));
        for (int minute = 0; minute < 5; minute++)
        {
            book.Apply(Minute("BTCUSDT", Ten.AddMinutes(minute), open: 100 + minute, close: 101 + minute, volume: 2));
        }

        ClosedCandle candle = book.Candle("BTCUSDT", FiveMinutes, Ten)!;

        Assert.That(candle, Is.EqualTo(new ClosedCandle(Ten, Ten.AddMinutes(5), 100, 106, 99, 105, 10)));
    }

    [Test]
    public void A_minute_without_trades_is_not_in_the_candle()
    {
        MarketBook book = Book(Ten.AddMinutes(6));
        foreach (int minute in new[] { 0, 1, 3, 4 })
        {
            book.Apply(Minute("BTCUSDT", Ten.AddMinutes(minute), open: 100, close: 100, volume: 3));
        }

        Assert.That(book.Candle("BTCUSDT", FiveMinutes, Ten)!.Volume, Is.EqualTo(12), "four minutes");
    }

    [Test]
    public void A_window_without_trades_has_no_candle()
    {
        MarketBook book = Book(Ten.AddMinutes(6));
        book.Apply(Minute("BTCUSDT", Ten.AddMinutes(5), open: 100, close: 100));

        Assert.That(book.Candle("BTCUSDT", FiveMinutes, Ten), Is.Null);
        Assert.That(book.Candle("ETHUSDT", FiveMinutes, Ten), Is.Null);
    }

    [Test]
    public void A_minute_told_twice_is_one_minute_with_the_new_volume()
    {
        MarketBook book = Book(Ten.AddMinutes(6));
        book.Apply(Minute("BTCUSDT", Ten.AddMinutes(5), open: 100, close: 100, volume: 1));
        book.Apply(Minute("BTCUSDT", Ten.AddMinutes(5), open: 100, close: 100, volume: 7));

        Assert.That(book.Minutes("BTCUSDT", Ten, Ten.AddMinutes(10)).Select(minute => (minute.OpenTime, minute.Volume)), Is.EqualTo(new[] { (Ten.AddMinutes(5), 7m) }));
    }

    [Test]
    public void A_candle_is_closed_after_the_delay_once_the_feed_told_the_minute_before_its_close()
    {
        var time = new FakeTimeProvider(Ten.AddHours(2));
        var book = new MarketBook(time, TimeSpan.FromSeconds(15));
        DateTimeOffset noon = Ten.AddHours(2);
        book.Apply(Minute("BTCUSDT", noon.AddMinutes(-1), open: 1, close: 1));

        Assert.That(book.Closed(noon), Is.False, "12:00:00: the delay has not passed");
        time.SetUtcNow(noon.AddSeconds(15));
        Assert.That(book.Closed(noon), Is.True, "12:00:15 with the minute of 11:59");
    }

    [Test]
    public void A_candle_is_not_closed_while_the_feed_is_silent()
    {
        DateTimeOffset noon = Ten.AddHours(2);
        var time = new FakeTimeProvider(noon.AddMinutes(5));
        var book = new MarketBook(time, TimeSpan.FromSeconds(15));
        book.Apply(Minute("BTCUSDT", noon.AddMinutes(-3), open: 1, close: 1));

        Assert.That(book.Closed(noon), Is.False, "the feed broke off at 11:58");
        book.Apply(Minute("BTCUSDT", noon.AddMinutes(-1), open: 1, close: 1));
        Assert.That(book.Closed(noon), Is.True, "the feed came back and caught up");
    }

    /// <summary>
    ///     Task 25.1: the book is past a moment once the feed told a minute that opens at it or later.
    /// </summary>
    [Test]
    public void The_book_is_past_a_moment_once_a_minute_opens_at_it()
    {
        DateTimeOffset noon = Ten.AddHours(2);
        var book = new MarketBook(new FakeTimeProvider(noon.AddMinutes(10)), TimeSpan.FromSeconds(15));
        Assert.That(book.Past(noon), Is.False, "no minute yet");

        book.Apply(Minute("BTCUSDT", noon.AddMinutes(-1), open: 1, close: 1));
        Assert.That((book.Closed(noon), book.Past(noon)), Is.EqualTo((true, false)), "the minute of 11:59 of one pair");
        book.Apply(Minute("ETHUSDT", noon, open: 1, close: 1));
        Assert.That(book.Past(noon), Is.True, "the minute of 12:00");
    }

    [Test]
    public void A_late_minute_replaces_the_one_in_the_book()
    {
        MarketBook book = Book(Ten.AddMinutes(6));
        book.Apply(Minute("BTCUSDT", Ten.AddMinutes(4), open: 100, close: 100));
        ClosedCandle before = book.Candle("BTCUSDT", FiveMinutes, Ten)!;

        book.Apply(Minute("BTCUSDT", Ten.AddMinutes(4), open: 100, close: 98));

        Assert.That((before.Close, book.Candle("BTCUSDT", FiveMinutes, Ten)!.Close), Is.EqualTo((100m, 98m)));
    }

    [Test]
    public void The_change_over_an_hour_is_from_the_close_of_the_minute_an_hour_before()
    {
        MarketBook book = Book(Ten.AddHours(1).AddMinutes(1));
        book.Apply(Minute("SOLUSDT", Ten.AddMinutes(-1), open: 100, close: 100));
        book.Apply(Minute("SOLUSDT", Ten.AddHours(1).AddMinutes(-1), open: 101, close: 101));

        MarketPair pair = book.Snapshot("SOLUSDT")!;

        Assert.That((pair.Price, pair.Change1h), Is.EqualTo((101m, (decimal?)0.01m)));
    }

    [Test]
    public void Without_a_minute_an_hour_before_the_change_is_from_the_last_minute_closed_before_it()
    {
        MarketBook book = Book(Ten.AddHours(1).AddMinutes(1));
        book.Apply(Minute("SOLUSDT", Ten.AddMinutes(-3), open: 200, close: 200));
        book.Apply(Minute("SOLUSDT", Ten.AddHours(1).AddMinutes(-1), open: 210, close: 210));

        Assert.That(book.Snapshot("SOLUSDT")!.Change1h, Is.EqualTo(0.05m));
    }

    [Test]
    public void A_pair_of_six_hours_has_the_change_of_1h_and_4h_and_no_change_and_turnover_of_24h()
    {
        DateTimeOffset listed = Ten.AddHours(-6);
        MarketBook book = Book(Ten.AddMinutes(1));
        for (DateTimeOffset minute = listed; minute < Ten; minute = minute.AddMinutes(1))
        {
            book.Apply(Minute("NEWUSDT", minute, open: 10, close: 10, volume: 1));
        }

        MarketPair pair = book.Snapshot("NEWUSDT")!;

        Assert.That((pair.Change1h, pair.Change4h), Is.EqualTo(((decimal?)0m, (decimal?)0m)));
        Assert.That((pair.Change24h, pair.Turnover24h), Is.EqualTo(((decimal?)null, (decimal?)null)));
    }

    /// <summary>
    ///     Task 18.18: right after the start the book begins a minute or two after a day back; a book that begins no later
    ///     than five minutes after the moment gives the change and turnover of 24 hours from its first minute.
    /// </summary>
    [TestCase(2, true)]
    [TestCase(5, true)]
    [TestCase(6, false)]
    public void Right_after_the_start_the_day_is_counted_from_the_first_minute_of_the_book(int late, bool counted)
    {
        DateTimeOffset last = Ten.AddMinutes(-1);
        MarketBook book = Book(Ten.AddMinutes(1));
        book.Apply(Minute("BTCUSDT", last.AddDays(-1).AddMinutes(late), open: 100, close: 100, volume: 1));
        book.Apply(Minute("BTCUSDT", last, open: 100, close: 110, volume: 1));

        MarketPair pair = book.Snapshot("BTCUSDT")!;

        Assert.That((pair.Change24h, pair.Turnover24h), Is.EqualTo(counted ? ((decimal?)0.1m, (decimal?)210m) : ((decimal?)null, (decimal?)null)));
    }

    [Test]
    public void The_turnover_of_24h_sums_the_turnover_of_the_minutes_of_the_day()
    {
        MarketBook book = Book(Ten.AddMinutes(1));
        book.Apply(Minute("BTCUSDT", Ten.AddDays(-1).AddMinutes(-1), open: 100, close: 100, volume: 5));
        book.Apply(Minute("BTCUSDT", Ten.AddHours(-5), open: 100, close: 100, volume: 2));
        book.Apply(Minute("BTCUSDT", Ten.AddMinutes(-1), open: 100, close: 110, volume: 3));

        MarketPair pair = book.Snapshot("BTCUSDT")!;

        Assert.That(pair.Turnover24h, Is.EqualTo(2 * 100m + 3 * 110m));
        Assert.That(pair.Change24h, Is.EqualTo(0.1m));
    }

    [Test]
    public void The_open_interest_in_USDT_is_the_coins_at_the_last_price()
    {
        MarketBook book = Book(Ten.AddMinutes(1));
        book.Apply(Minute("SOLUSDT", Ten.AddMinutes(-1), open: 238.42m, close: 238.42m));
        book.Apply(new LivePoint(LivePointKind.OpenInterest, "SOLUSDT", Ten.AddMinutes(-5), 24_000));
        book.Apply(new LivePoint(LivePointKind.FundingRate, "SOLUSDT", Ten.AddMinutes(-5), 0.000184m));

        MarketPair pair = book.Snapshot("SOLUSDT")!;

        Assert.That((pair.OpenInterest, pair.OpenInterestUsdt, pair.FundingRate), Is.EqualTo(((decimal?)24_000m, (decimal?)5_722_080m, (decimal?)0.000184m)));
    }

    [Test]
    public void The_next_payment_is_the_last_one_and_the_step_between_the_last_two()
    {
        MarketBook book = Book(Ten.AddHours(12));
        book.Apply(Minute("SOLUSDT", Ten.AddHours(12).AddMinutes(-1), open: 1, close: 1));
        book.Apply(new LivePoint(LivePointKind.FundingPayment, "SOLUSDT", Ten.AddHours(-2), 0.0001m));

        Assert.That(book.Snapshot("SOLUSDT")!.NextFunding, Is.Null, "one payment: no step");

        book.Apply(new LivePoint(LivePointKind.FundingPayment, "SOLUSDT", Ten.AddHours(6), 0.0002m));

        Assert.That(book.Snapshot("SOLUSDT")!.NextFunding, Is.EqualTo(Ten.AddHours(14)));
        // A payment at the close belongs to the next candle (task 27.3): the close at its time does not see it.
        Assert.That(book.LastPayment("SOLUSDT", Ten.AddHours(6).AddMinutes(5)), Is.EqualTo(new FundingPayment(Ten.AddHours(6), 0.0002m)));
        Assert.That(book.LastPayment("SOLUSDT", Ten.AddHours(6)), Is.EqualTo(new FundingPayment(Ten.AddHours(-2), 0.0001m)));
    }

    [Test]
    public void A_pair_that_left_the_set_is_no_longer_kept()
    {
        MarketBook book = Book(Ten.AddMinutes(1));
        book.Apply(Minute("BTCUSDT", Ten.AddMinutes(-1), open: 1, close: 1));
        book.Apply(Minute("ETHUSDT", Ten.AddMinutes(-1), open: 1, close: 1));

        book.Apply(new MarketPairs([new Instrument("btc", "BTCUSDT")]));

        Assert.That(book.Symbols, Is.EqualTo(new[] { "BTCUSDT" }));
        Assert.That(book.Snapshot("ETHUSDT"), Is.Null);
    }

    /// <summary>
    ///     Change add-instrument-kind-filter, task 3.2: spec market-overview «Вид пары» — the snapshot has the kind of the last
    ///     set of pairs (scenario «Тип сменился»), and a pair the feed has not listed yet is crypto.
    /// </summary>
    [Test]
    public void The_snapshot_has_the_kind_of_the_last_set_of_pairs()
    {
        MarketBook book = Book(Ten.AddMinutes(1));
        book.Apply(Minute("BTCUSDT", Ten.AddMinutes(-1), open: 1, close: 1));
        book.Apply(Minute("NEWUSDT", Ten.AddMinutes(-1), open: 1, close: 1));
        Assert.That(book.Snapshot("NEWUSDT")!.Kind, Is.EqualTo(InstrumentKind.Crypto), "before the first set of pairs");

        book.Apply(new MarketPairs([new Instrument("btc", "BTCUSDT"), new Instrument("new", "NEWUSDT", InstrumentKind.Crypto)]));
        Assert.That(book.Snapshot("NEWUSDT")!.Kind, Is.EqualTo(InstrumentKind.Crypto));

        book.Apply(new MarketPairs([new Instrument("btc", "BTCUSDT"), new Instrument("new", "NEWUSDT", InstrumentKind.Stock)]));

        Assert.That(book.Snapshot("NEWUSDT")!.Kind, Is.EqualTo(InstrumentKind.Stock));
        Assert.That(book.Snapshot("BTCUSDT")!.Kind, Is.EqualTo(InstrumentKind.Crypto));
    }

    /// <summary>
    ///     Change add-pump-events, task 1.2 (design.md, decision 3): the kind of a pair comes from the last set of pairs; a
    ///     share of MOEX and a symbol the book does not know have none.
    /// </summary>
    [Test]
    public void The_kind_of_a_pair_is_that_of_the_set_of_pairs_and_none_for_a_share_or_an_unknown_symbol()
    {
        MarketBook book = Book(Ten.AddMinutes(1));
        var sber = Instrument.ShareOf("sber", "SBER", new ShareTerms("uid-sber", "Сбер Банк", 10, 0.01m, ShortEnabled: true));
        book.Apply(new MarketPairs([new Instrument("btc", "BTCUSDT"), new Instrument("tsla", "TSLAUSDT", InstrumentKind.Stock)]) { Shares = [sber] });
        book.Apply(Minute("SBER", Ten.AddMinutes(-1), open: 1, close: 1));

        Assert.Multiple(() =>
        {
            Assert.That(book.KindOf("BTCUSDT"), Is.EqualTo(InstrumentKind.Crypto));
            Assert.That(book.KindOf("TSLAUSDT"), Is.EqualTo(InstrumentKind.Stock));
            Assert.That(book.KindOf("SBER"), Is.Null, "a share of MOEX");
            Assert.That(book.KindOf("NOSUCHUSDT"), Is.Null, "an unknown symbol");
        });
    }

    [Test]
    public void A_minute_older_than_a_day_and_an_hour_before_the_newest_is_dropped()
    {
        MarketBook book = Book(Ten.AddMinutes(1));
        book.Apply(Minute("BTCUSDT", Ten.AddHours(-26), open: 1, close: 1));
        book.Apply(Minute("BTCUSDT", Ten.AddMinutes(-1), open: 1, close: 1));

        Assert.That(book.Minutes("BTCUSDT", Ten.AddDays(-2), Ten).Count(), Is.EqualTo(1));
    }

    /// <summary>
    ///     Change add-setup-strategies, task 9.1 (design.md, decision 12): spec market-live-feed «Минута с нулевым объёмом».
    ///     The minute of 10:02 is told with volume 0 and a high and a low no minute with trades has: the candle and the minutes
    ///     of an idea do not see it.
    /// </summary>
    [Test]
    public void A_minute_with_a_volume_of_zero_is_not_in_the_candle()
    {
        MarketBook book = Book(Ten.AddMinutes(6));
        foreach (int minute in new[] { 0, 1, 3, 4 })
        {
            book.Apply(Minute("BTCUSDT", Ten.AddMinutes(minute), open: 100, close: 100, volume: 3));
        }

        book.Apply(new LiveMinute("BTCUSDT", Ten.AddMinutes(2), 100, 150, 50, 100, 0, 0));

        Assert.That(book.Candle("BTCUSDT", FiveMinutes, Ten), Is.EqualTo(new ClosedCandle(Ten, Ten.AddMinutes(5), 100, 101, 99, 100, 12)), "four minutes with trades");
        Assert.That(book.Minutes("BTCUSDT", Ten, Ten.AddMinutes(5)).Select(minute => minute.OpenTime.Minute), Is.EqualTo(new[] { 0, 1, 3, 4 }));
    }

    /// <summary>
    ///     Task 9.1: spec market-live-feed «Окно из минут с нулевым объёмом». The pair has no candle there, while the clock of
    ///     the feed counts its minutes.
    /// </summary>
    [Test]
    public void A_window_of_minutes_with_a_volume_of_zero_has_no_candle()
    {
        MarketBook book = Book(Ten.AddMinutes(6));
        for (int minute = 0; minute < 5; minute++)
        {
            book.Apply(Minute("BTCUSDT", Ten.AddMinutes(minute), open: 100, close: 100, volume: 0));
        }

        Assert.That(book.Candle("BTCUSDT", FiveMinutes, Ten), Is.Null);
        Assert.That(book.Minutes("BTCUSDT", Ten, Ten.AddMinutes(5)), Is.Empty);
        Assert.That((book.LastMinute, book.LastMinuteOf("BTCUSDT"), book.CoveredFrom), Is.EqualTo(((DateTimeOffset?)Ten.AddMinutes(4), (DateTimeOffset?)Ten.AddMinutes(4), (DateTimeOffset?)Ten)));
        Assert.That(book.Holds(FiveMinutes, Ten), Is.True, "the book holds the window: it has no trades");
    }

    /// <summary>
    ///     Task 9.1: spec market-live-feed «Нулевая минута закрывает свечу». For «Момент закрытия свечи» and «Закрытие свечи при
    ///     догоне» a minute with a volume of zero is a minute of the feed.
    /// </summary>
    [Test]
    public void A_minute_with_a_volume_of_zero_closes_the_candle()
    {
        DateTimeOffset noon = Ten.AddHours(2);
        var book = new MarketBook(new FakeTimeProvider(noon.AddSeconds(15)), TimeSpan.FromSeconds(15));
        book.Apply(Minute("BTCUSDT", noon.AddMinutes(-1), open: 1, close: 1, volume: 0));

        Assert.That(book.Closed(noon), Is.True, "12:00:15 with the minute of 11:59 without trades");
        Assert.That(book.Past(noon), Is.False, "the minute of 12:00 has not come");
        book.Apply(Minute("ETHUSDT", noon, open: 1, close: 1, volume: 0));
        Assert.That(book.Past(noon), Is.True, "the minute of 12:00 without trades");
    }

    /// <summary>
    ///     Task 9.1: a payment and the now of an idea are priced at the close of the last minute with trades, as the minute path
    ///     of a backtest prices them; a minute with a volume of zero is none.
    /// </summary>
    [Test]
    public void The_close_before_a_moment_is_of_the_last_minute_with_trades()
    {
        MarketBook book = Book(Ten.AddMinutes(6));
        book.Apply(Minute("BTCUSDT", Ten, open: 100, close: 101));
        book.Apply(Minute("BTCUSDT", Ten.AddMinutes(1), open: 101, close: 90, volume: 0));

        Assert.That(book.CloseBefore("BTCUSDT", Ten.AddMinutes(2)), Is.EqualTo(101m));
    }

    /// <summary>
    ///     Change add-idea-score, task 5.6: spec market-live-feed «Точки OI в живых данных» — the candle of 1h closed at 12:00
    ///     gets the point of 11:55, or that of 11:50 when the one of 11:55 did not come; a point at the close is the next
    ///     candle's, and one told after the close with an earlier time is seen by the next close.
    /// </summary>
    [Test]
    public void The_close_of_a_candle_gets_the_last_point_of_open_interest_before_it()
    {
        MarketBook book = Book(Ten.AddHours(2));
        DateTimeOffset noon = Ten.AddHours(2);
        book.Apply(new LivePoint(LivePointKind.OpenInterest, "SOLUSDT", noon.AddMinutes(-10), 4_800_000m));
        book.Apply(new LivePoint(LivePointKind.OpenInterest, "SOLUSDT", noon.AddMinutes(-5), 4_900_000m));
        book.Apply(new LivePoint(LivePointKind.OpenInterest, "SOLUSDT", noon, 5_000_000m));
        book.Apply(new LivePoint(LivePointKind.OpenInterest, "BTCUSDT", noon.AddMinutes(-10), 1m));

        Assert.That(book.LastOpenInterest("SOLUSDT", noon), Is.EqualTo(new OpenInterestPoint(noon.AddMinutes(-5), 4_900_000m)));
        Assert.That(book.LastOpenInterest("BTCUSDT", noon), Is.EqualTo(new OpenInterestPoint(noon.AddMinutes(-10), 1m)), "a pair whose point of 11:55 did not come");
        Assert.That(book.LastOpenInterest("SOLUSDT", noon.AddHours(1)), Is.EqualTo(new OpenInterestPoint(noon, 5_000_000m)), "the point at the close is the next candle's");
        Assert.That(book.LastOpenInterest("ETHUSDT", noon), Is.Null);
        Assert.That(book.LastOpenInterest("SOLUSDT", noon.AddMinutes(-10)), Is.Null, "nothing before the first point");

        book.Apply(new LivePoint(LivePointKind.OpenInterest, "SOLUSDT", noon.AddMinutes(55), 5_100_000m));
        book.Apply(new LivePoint(LivePointKind.OpenInterest, "SOLUSDT", noon.AddMinutes(50), 5_050_000m));

        Assert.That(book.LastOpenInterest("SOLUSDT", noon.AddMinutes(55)), Is.EqualTo(new OpenInterestPoint(noon.AddMinutes(50), 5_050_000m)), "told late, seen by the next close");
    }

    [Test]
    public void The_points_of_open_interest_are_kept_25_hours()
    {
        MarketBook book = Book(Ten);
        for (int step = 0; step <= 26 * 12; step++)
        {
            book.Apply(new LivePoint(LivePointKind.OpenInterest, "SOLUSDT", Ten.AddMinutes(5 * step), step));
        }

        DateTimeOffset newest = Ten.AddHours(26);
        Assert.That(book.LastOpenInterest("SOLUSDT", newest - MarketBook.Kept + TimeSpan.FromMinutes(1))!.Time, Is.EqualTo(newest - MarketBook.Kept), "a day and an hour back");
        Assert.That(book.LastOpenInterest("SOLUSDT", newest - MarketBook.Kept), Is.Null, "older ones are gone");
        Assert.That(book.Snapshot("SOLUSDT"), Is.Null, "the snapshot needs a minute");
    }

    /// <summary>
    ///     Change add-idea-score, task 6.2: spec market-live-feed «Объём покупок свечи из минут» — the candle of 5m sums the buy
    ///     volumes of its minutes; one minute with trades without it leaves the candle without one, and the candle is built.
    /// </summary>
    [TestCase(false, 10)]
    [TestCase(true, null)]
    public void The_buy_volume_of_a_candle_is_the_sum_of_its_minutes(bool missing, int? expected)
    {
        MarketBook book = Book(Ten.AddMinutes(6));
        decimal[] bought = [1, 2, 0, 3, 4];
        for (int minute = 0; minute < 5; minute++)
        {
            decimal? buyVolume = missing && minute == 3 ? null : bought[minute];
            book.Apply(Minute("SOLUSDT", Ten.AddMinutes(minute), 100, 101, volume: 5) with { BuyVolume = buyVolume });
        }

        book.Apply(Minute("SOLUSDT", Ten.AddMinutes(5), 101, 101, volume: 0));

        ClosedCandle candle = book.Candle("SOLUSDT", FiveMinutes, Ten)!;
        Assert.That(candle.BuyVolume, Is.EqualTo((decimal?)expected));
        Assert.That((candle.Open, candle.Close, candle.Volume), Is.EqualTo((100m, 101m, 25m)), "the candle is built as before");
    }

    [Test]
    public void A_minute_without_trades_does_not_take_the_buy_volume_of_the_candle_away()
    {
        MarketBook book = Book(Ten.AddMinutes(6));
        book.Apply(Minute("SOLUSDT", Ten, 100, 101, volume: 5) with { BuyVolume = 2 });
        book.Apply(Minute("SOLUSDT", Ten.AddMinutes(1), 101, 101, volume: 0));

        Assert.That(book.Candle("SOLUSDT", FiveMinutes, Ten)!.BuyVolume, Is.EqualTo(2m));
    }

    /// <summary>
    ///     Change add-pair-window-stats, task 1.2: spec pair-windows «Окна снимка пары» — «Окно 4 часа»: the last minute opened at
    ///     14:36, the window of 4 hours holds the 240 minutes opened from 10:37 to 14:36.
    /// </summary>
    [Test]
    public void The_window_of_4_hours_holds_the_minutes_opened_from_10_37_to_14_36()
    {
        DateTimeOffset last = At(14, 36);
        MarketBook book = Book(last.AddMinutes(1));
        for (DateTimeOffset minute = At(10, 30); minute <= last; minute = minute.AddMinutes(1))
        {
            book.Apply(Minute("SOLUSDT", minute, open: 10, close: 10, volume: minute == At(10, 37) ? 100 : 1));
        }

        PairWindow window = WindowOf(book.Snapshot("SOLUSDT")!, 4);

        Assert.That(window.Volume, Is.EqualTo(100m + 239), "the minute of 10:37 is the first of the window, that of 10:36 is out");
    }

    /// <summary>
    ///     Task 1.2: «Окна сдвигаются» — once the minute of 14:37 closed, the window of 4 hours holds 10:38 to 14:37.
    /// </summary>
    [Test]
    public void The_windows_move_with_the_next_closed_minute()
    {
        MarketBook book = Book(At(14, 38));
        for (DateTimeOffset minute = At(10, 30); minute <= At(14, 36); minute = minute.AddMinutes(1))
        {
            book.Apply(Minute("SOLUSDT", minute, open: 10, close: 10, volume: minute == At(10, 37) ? 100 : 1));
        }

        decimal? before = WindowOf(book.Snapshot("SOLUSDT")!, 4).Volume;
        book.Apply(Minute("SOLUSDT", At(14, 37), open: 10, close: 10, volume: 1));

        Assert.That((before, WindowOf(book.Snapshot("SOLUSDT")!, 4).Volume), Is.EqualTo(((decimal?)339m, (decimal?)240m)));
    }

    /// <summary>
    ///     Change redesign-pair-page, task 4.3: spec pair-windows «Окна снимка пары» — ten windows from 5 minutes to 24 hours, in
    ///     their order.
    /// </summary>
    [Test]
    public void The_snapshot_has_ten_windows_from_5_minutes_to_24_hours()
    {
        MarketBook book = Book(Ten.AddMinutes(1));
        book.Apply(Minute("SOLUSDT", Ten, open: 10, close: 10));

        Assert.That(book.Snapshot("SOLUSDT")!.Windows.Select(window => window.Minutes), Is.EqualTo(new[] { 5, 15, 30, 60, 240, 480, 720, 960, 1200, 1440 }));
    }

    /// <summary>
    ///     Task 4.3: «Окно 5 минут» — the last minute opened at 14:36, the window of 5 minutes holds the minutes opened from 14:32
    ///     to 14:36.
    /// </summary>
    [Test]
    public void The_window_of_5_minutes_holds_the_minutes_opened_from_14_32_to_14_36()
    {
        DateTimeOffset last = At(14, 36);
        MarketBook book = Book(last.AddMinutes(1));
        for (DateTimeOffset minute = At(14, 20); minute <= last; minute = minute.AddMinutes(1))
        {
            book.Apply(Minute("SOLUSDT", minute, open: 10, close: 10, volume: minute == At(14, 32) ? 100 : 1));
        }

        PairWindow window = book.Snapshot("SOLUSDT")!.Windows.Single(item => item.Minutes == 5);

        Assert.That(window.Volume, Is.EqualTo(100m + 4), "the minute of 14:32 is the first of the window, that of 14:31 is out");
    }

    /// <summary>
    ///     Task 4.3: spec pair-windows «Чистые покупки в окне» — «Покупателей больше»: the window of 4 hours turned over 620 million
    ///     USDT, the buyers started 55 % of the volume of every minute; its net buys are +62 million.
    /// </summary>
    [Test]
    public void The_net_buys_of_4_hours_are_62_million_when_the_buyers_started_55_percent_of_620_million()
    {
        DateTimeOffset last = At(14, 36);
        MarketBook book = Book(last.AddMinutes(1));
        book.Apply(Minute("SOLUSDT", last.AddHours(-4), open: 238, close: 238, volume: 1) with { BuyVolume = 1 });
        for (DateTimeOffset minute = last.AddHours(-4).AddMinutes(1); minute <= last; minute = minute.AddMinutes(1))
        {
            book.Apply(new LiveMinute("SOLUSDT", minute, 238, 239, 237, 238, 1_000, 620_000_000m / 240) { BuyVolume = 550 });
        }

        PairWindow window = WindowOf(book.Snapshot("SOLUSDT")!, 4);

        // 620 million over 240 minutes is no whole number of a minute: the sums are compared to the cent.
        Assert.That((Math.Round(window.Turnover!.Value, 2), Math.Round(window.NetBuys!.Value, 2)), Is.EqualTo((620_000_000m, 62_000_000m)));
    }

    /// <summary>
    ///     Task 4.3: «Покупки неизвестны» — the net buys are empty where the share of buys is: a window whose known buy volume is
    ///     under 90 % of its volume.
    /// </summary>
    [Test]
    public void The_net_buys_are_empty_with_the_share_of_buys()
    {
        DateTimeOffset last = At(14, 36);
        MarketBook book = Book(last.AddMinutes(1));
        for (DateTimeOffset minute = last.AddHours(-25); minute <= last; minute = minute.AddMinutes(1))
        {
            decimal? bought = minute > last.AddHours(-6) ? 6 : null;
            book.Apply(Minute("SOLUSDT", minute, open: 100, close: 100, volume: 10) with { BuyVolume = bought });
        }

        MarketPair pair = book.Snapshot("SOLUSDT")!;

        Assert.Multiple(() =>
        {
            // 6 of 10 bought in every minute: the net is a fifth of the turnover.
            Assert.That(WindowOf(pair, 4).NetBuys, Is.EqualTo((decimal?)(240 * 10 * 100m * 0.2m)));
            Assert.That(pair.Windows.Select(window => window.BuyShare is null), Is.EqualTo(pair.Windows.Select(window => window.NetBuys is null)));
            Assert.That(WindowOf(pair, 24).NetBuys, Is.Null);
        });
    }

    /// <summary>
    ///     Change redesign-pair-page, review of group 4: the last minute opened at 14:36, the newest point of open interest is of
    ///     14:24 — inside the grace of 15 minutes of the pair, but older than the start of the window of 5 minutes, 14:32. The
    ///     window has its price, its turnover and its net buys, and no change of the open interest — not «+0.0 %» from the
    ///     same point at both ends — and so no status.
    /// </summary>
    [Test]
    public void A_window_without_a_point_of_open_interest_inside_it_has_no_change_of_it_and_no_status()
    {
        DateTimeOffset last = At(14, 36);
        MarketBook book = Book(last.AddMinutes(1));
        for (DateTimeOffset minute = At(13, 30); minute <= last; minute = minute.AddMinutes(1))
        {
            decimal close = minute < At(14, 32) ? 100 : 102;
            book.Apply(Minute("SOLUSDT", minute, open: close, close: close, volume: 10) with { BuyVolume = 6 });
        }

        for (DateTimeOffset point = At(13, 0); point <= At(14, 24); point = point.AddMinutes(4))
        {
            book.Apply(Interest(point, 1_000_000 + (point - At(13, 0)).Minutes * 1_000));
        }

        PairWindow window = book.Snapshot("SOLUSDT")!.Windows.Single(item => item.Minutes == 5);

        Assert.Multiple(() =>
        {
            Assert.That(window.Change, Is.EqualTo(0.02m), "the price of the window is there");
            Assert.That((window.Turnover, window.NetBuys), Is.EqualTo(((decimal?)5 * 10 * 102, (decimal?)5 * 10 * 102 * 0.2m)));
            Assert.That(window.OpenInterestChange, Is.Null);
            Assert.That(window.Status, Is.Null);
        });
    }

    /// <summary>
    ///     Change redesign-pair-page, review of group 4: the change of the open interest of a window is counted only over a
    ///     span between the point at its start and the newest point no shorter than half the window, the newest point inside
    ///     the window; otherwise the window has no change of it and no status. The points come every 5 minutes.
    /// </summary>
    /// <param name="end">The end of the windows: the close of the last minute, as hh:mm of the day.</param>
    /// <param name="minutes">The window.</param>
    /// <param name="points">The times of the points of open interest, as hh:mm of the day.</param>
    /// <param name="counted">Whether the window has its change of the open interest and its status.</param>
    [TestCase("14:37", 15, new[] { "14:20", "14:24" }, false, TestName = "15 minutes, 14:20 to 14:24: 4 minutes is under half the window")]
    [TestCase("14:37", 15, new[] { "14:20", "14:35" }, true, TestName = "15 minutes, 14:20 to 14:35: 15 minutes")]
    [TestCase("14:37", 15, new[] { "14:20", "14:30" }, true, TestName = "15 minutes, 14:20 to 14:30, a point missed: 10 minutes")]
    [TestCase("14:38", 5, new[] { "14:30", "14:35" }, true, TestName = "5 minutes from 14:33, 14:30 to 14:35: 5 minutes, the newest inside")]
    [TestCase("14:40", 5, new[] { "14:30", "14:35" }, false, TestName = "5 minutes from 14:35, newest at 14:35: not after the start")]
    public void The_change_of_open_interest_of_a_window_needs_half_the_window_covered(string end, int minutes, string[] points, bool counted)
    {
        DateTimeOffset close = Time(end);
        DateTimeOffset last = close.AddMinutes(-1);
        MarketBook book = Book(close);
        for (DateTimeOffset minute = At(13, 0); minute <= last; minute = minute.AddMinutes(1))
        {
            decimal price = minute <= last.AddMinutes(-minutes) ? 100 : 101;
            book.Apply(Minute("SOLUSDT", minute, open: price, close: price));
        }

        decimal coins = 1_000_000;
        foreach (string point in points)
        {
            book.Apply(Interest(Time(point), coins));
            coins += 10_000;
        }

        PairWindow window = book.Snapshot("SOLUSDT")!.Windows.Single(item => item.Minutes == minutes);

        Assert.Multiple(() =>
        {
            Assert.That(window.Change, Is.EqualTo(0.01m), "the price of the window is there");
            Assert.That(window.OpenInterestChange is not null, Is.EqualTo(counted));
            Assert.That(window.Status is not null, Is.EqualTo(counted));
        });
    }

    /// <summary>
    ///     Change redesign-pair-page, review of group 4: with a feed of a point every 5 minutes the window of 24 hours has its
    ///     change of the open interest as before.
    /// </summary>
    [Test]
    public void The_window_of_24_hours_has_its_change_of_open_interest_with_a_point_every_5_minutes()
    {
        DateTimeOffset last = At(14, 36);
        DateTimeOffset end = last.AddMinutes(1);
        MarketBook book = Book(end);
        book.Apply(Minute("SOLUSDT", last.AddHours(-24), open: 100, close: 100));
        book.Apply(Minute("SOLUSDT", last, open: 103, close: 103));
        for (DateTimeOffset point = end.AddHours(-25); point <= end; point = point.AddMinutes(5))
        {
            book.Apply(Interest(point, point < end.AddMinutes(-2) ? 1_000 : 1_050));
        }

        PairWindow window = WindowOf(book.Snapshot("SOLUSDT")!, 24);

        Assert.That((window.OpenInterestChange, window.Status), Is.EqualTo(((decimal?)0.05m, (PairStatus?)PairStatus.LongsOpening)));
    }

    /// <summary>
    ///     Change redesign-pair-page, review of group 4: the point at the start of a window is no older than the start by the
    ///     grace of 15 minutes — a window of 4 hours from 10:37 whose last point before it is of 09:00 has no change of the
    ///     open interest.
    /// </summary>
    [Test]
    public void The_point_at_the_start_of_a_window_is_no_older_than_its_start_by_15_minutes()
    {
        DateTimeOffset last = At(14, 36);
        MarketBook book = Book(last.AddMinutes(1));
        book.Apply(Minute("SOLUSDT", At(10, 36), open: 230, close: 230));
        book.Apply(Minute("SOLUSDT", last, open: 238, close: 238));
        book.Apply(Interest(At(9, 0), 4_000_000));
        book.Apply(Interest(At(14, 35), 4_784_000));

        PairWindow window = WindowOf(book.Snapshot("SOLUSDT")!, 4);

        Assert.That((window.Change is not null, window.OpenInterestChange, window.Status), Is.EqualTo((true, (decimal?)null, (PairStatus?)null)));
    }

    /// <summary>
    ///     Task 4.3: spec pair-windows «Статус окна» — «Статус за час»: in the window of an hour the price rose by 1.2 % and the
    ///     open interest by 0.8 %, its status opens longs; «OI окна пуст»: a window without the change of the open interest has
    ///     no status.
    /// </summary>
    [Test]
    public void The_status_of_a_window_is_by_its_change_of_price_and_of_open_interest()
    {
        DateTimeOffset last = At(14, 36);
        MarketBook book = Book(last.AddMinutes(1));
        book.Apply(Minute("SOLUSDT", last.AddHours(-1), open: 100, close: 100));
        book.Apply(Minute("SOLUSDT", last, open: 101.2m, close: 101.2m));
        book.Apply(Interest(last.AddHours(-1).AddMinutes(-5), 1_000_000));
        book.Apply(Interest(last, 1_008_000));

        MarketPair pair = book.Snapshot("SOLUSDT")!;

        Assert.Multiple(() =>
        {
            Assert.That(WindowOf(pair, 1).Status, Is.EqualTo(PairStatus.LongsOpening));
            Assert.That(WindowOf(pair, 24).OpenInterestChange, Is.Null);
            Assert.That(WindowOf(pair, 24).Status, Is.Null);
        });
    }

    /// <summary>
    ///     Task 1.2: spec pair-windows «Изменение цены в окне» — «Изменение за 8 часов».
    /// </summary>
    [Test]
    public void The_change_over_8_hours_is_from_the_close_of_the_minute_8_hours_before()
    {
        MarketBook book = Book(At(14, 37));
        book.Apply(Minute("SOLUSDT", At(6, 36), open: 231.25m, close: 231.25m));
        book.Apply(Minute("SOLUSDT", At(14, 36), open: 238.42m, close: 238.42m));

        decimal? change = WindowOf(book.Snapshot("SOLUSDT")!, 8).Change;

        Assert.That(change, Is.EqualTo((238.42m / 231.25m) - 1));
        Assert.That(Math.Round(change!.Value, 4), Is.EqualTo(0.0310m), "+3.10 %");
    }

    /// <summary>
    ///     Task 1.2: «Сутки совпадают со снимком» and «Оборот суток совпадает со снимком» — the changes of 1, 4 and 24 hours and
    ///     the turnover of 24 hours of the snapshot are those of its windows.
    /// </summary>
    [Test]
    public void The_changes_and_the_turnover_of_the_snapshot_are_those_of_its_windows()
    {
        DateTimeOffset last = At(14, 36);
        MarketBook book = Book(last.AddMinutes(1));
        int step = 0;
        for (DateTimeOffset minute = last.AddHours(-25).AddMinutes(1); minute <= last; minute = minute.AddMinutes(1), step++)
        {
            decimal close = 200 + (step % 37) - (step % 11 * 0.5m);
            book.Apply(Minute("SOLUSDT", minute, open: close, close: close, volume: 1 + (step % 5)));
        }

        MarketPair pair = book.Snapshot("SOLUSDT")!;

        Assert.That(
            (pair.Change1h, pair.Change4h, pair.Change24h, pair.Turnover24h),
            Is.EqualTo((WindowOf(pair, 1).Change, WindowOf(pair, 4).Change, WindowOf(pair, 24).Change, WindowOf(pair, 24).Turnover)));
        Assert.That(pair.Windows.All(window => window.Change is not null && window.Turnover is not null), Is.True);
    }

    /// <summary>
    ///     Task 1.2: «Пара моложе окна», «Оборот молодой пары», «Фандинг молодой пары» — a pair of six hours with one payment
    ///     has the windows of 1 and 4 hours and none longer.
    /// </summary>
    [Test]
    public void A_pair_of_six_hours_has_the_windows_of_1_and_4_hours_only()
    {
        MarketBook book = Book(Ten.AddMinutes(1));
        for (DateTimeOffset minute = Ten.AddHours(-6); minute < Ten; minute = minute.AddMinutes(1))
        {
            book.Apply(Minute("NEWUSDT", minute, open: 10, close: 10, volume: 1) with { BuyVolume = 1 });
        }

        book.Apply(new LivePoint(LivePointKind.FundingPayment, "NEWUSDT", Ten.AddHours(-2), 0.0001m));

        MarketPair pair = book.Snapshot("NEWUSDT")!;

        Assert.Multiple(() =>
        {
            foreach (int hours in new[] { 1, 4 })
            {
                PairWindow window = WindowOf(pair, hours);
                Assert.That((window.Change, window.Turnover, window.Volume, window.BuyShare), Is.EqualTo(((decimal?)0m, (decimal?)(hours * 600m), (decimal?)(hours * 60m), (decimal?)1m)), $"{hours} h");
            }

            Assert.That(WindowOf(pair, 1).FundingSum, Is.EqualTo(0m), "1 h: the payment was two hours ago");
            Assert.That(WindowOf(pair, 4).FundingSum, Is.EqualTo(0.0001m), "4 h");
            foreach (int hours in new[] { 8, 12, 16, 20, 24 })
            {
                Assert.That(WindowOf(pair, hours), Is.EqualTo(new PairWindow(hours * 60, null, null, null, null, null, null)), $"{hours} h");
            }
        });
    }

    /// <summary>
    ///     Task 1.2: spec pair-windows «Оборот и объём окна» — «Оборот за час»: the 60 minutes of the window sum 756 000 SOL for
    ///     180 000 000 USDT; the minute an hour before the last one is not in it.
    /// </summary>
    [Test]
    public void The_turnover_and_the_volume_of_an_hour_sum_the_minutes_of_the_window()
    {
        DateTimeOffset last = At(14, 36);
        MarketBook book = Book(last.AddMinutes(1));
        book.Apply(new LiveMinute("SOLUSDT", last.AddHours(-1), 238, 238, 238, 238, 99_999, 99_999 * 238m));
        for (DateTimeOffset minute = last.AddMinutes(-59); minute <= last; minute = minute.AddMinutes(1))
        {
            book.Apply(new LiveMinute("SOLUSDT", minute, 238, 239, 237, 238, 12_600, 3_000_000));
        }

        PairWindow window = WindowOf(book.Snapshot("SOLUSDT")!, 1);

        Assert.That((window.Turnover, window.Volume), Is.EqualTo(((decimal?)180_000_000m, (decimal?)756_000m)));
    }

    /// <summary>
    ///     Task 1.2: spec pair-windows «Доля покупок в окне» — «Покупок больше»; task 7.2: «Покупки неизвестны у одной минуты» —
    ///     a minute with trades without the buy volume leaves the share over the other minutes; a minute without trades does
    ///     not count.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public void The_buy_share_of_a_window_is_over_its_minutes_with_a_known_buy_volume(bool unknown)
    {
        DateTimeOffset last = At(14, 36);
        MarketBook book = Book(last.AddMinutes(1));
        book.Apply(Minute("SOLUSDT", last.AddHours(-4), open: 238, close: 238, volume: 1) with { BuyVolume = null });
        for (DateTimeOffset minute = last.AddMinutes(-239); minute <= last; minute = minute.AddMinutes(1))
        {
            decimal? bought = unknown && minute == last.AddMinutes(-30) ? null : 1_441_000m / 240;
            book.Apply(Minute("SOLUSDT", minute, open: 238, close: 238, volume: 2_620_000m / 240) with { BuyVolume = bought });
        }

        book.Apply(Minute("SOLUSDT", last.AddMinutes(-10), open: 238, close: 238, volume: 0) with { BuyVolume = null });

        PairWindow window = WindowOf(book.Snapshot("SOLUSDT")!, 4);

        Assert.That(window.Volume, Is.EqualTo(2_620_000m / 240 * 239).Within(0.0001m), "the minute of 14:26 without trades has no volume");
        Assert.That(window.BuyShare, Is.EqualTo(0.55m).Within(0.0000001m), "55 %");
        Assert.That(window.Turnover, Is.Not.Null, "the turnover is counted either way");
    }

    /// <summary>
    ///     Task 7.2: «Покупки известны у малой части окна» — after the start the minutes older than 6 hours came without the
    ///     buy volume: the windows of 1 and 4 hours have a share, those of 8 hours and longer (75 % and less of the volume
    ///     known) have none.
    /// </summary>
    [Test]
    public void A_window_whose_known_buy_volume_is_under_90_percent_of_its_volume_has_no_buy_share()
    {
        DateTimeOffset last = At(14, 36);
        MarketBook book = Book(last.AddMinutes(1));
        for (DateTimeOffset minute = last.AddHours(-24); minute <= last; minute = minute.AddMinutes(1))
        {
            decimal? bought = minute > last.AddHours(-6) ? 5 : null;
            book.Apply(Minute("SOLUSDT", minute, open: 100, close: 100, volume: 10) with { BuyVolume = bought });
        }

        MarketPair pair = book.Snapshot("SOLUSDT")!;

        Assert.Multiple(() =>
        {
            Assert.That((WindowOf(pair, 1).BuyShare, WindowOf(pair, 4).BuyShare), Is.EqualTo(((decimal?)0.5m, (decimal?)0.5m)));
            Assert.That(pair.Windows.Where(window => window.Minutes >= 480).Select(window => window.BuyShare), Is.All.Null);
        });
    }

    /// <summary>
    ///     Task 7.2: the edge of 90 % — 9 of the 10 equal minutes known give the share, 8 of 10 do not.
    /// </summary>
    [TestCase(9, 0.5)]
    [TestCase(8, null)]
    public void The_buy_share_needs_90_percent_of_the_volume_known(int known, double? share)
    {
        DateTimeOffset last = At(14, 36);
        MarketBook book = Book(last.AddMinutes(1));
        book.Apply(Minute("SOLUSDT", last.AddHours(-1), open: 100, close: 100, volume: 0));
        for (int index = 0; index < 60; index++)
        {
            DateTimeOffset minute = last.AddMinutes(-index);
            decimal volume = index < 10 ? 60 : 0;
            decimal? bought = index < known ? 30 : null;
            book.Apply(Minute("SOLUSDT", minute, open: 100, close: 100, volume: volume) with { BuyVolume = bought });
        }

        Assert.That(WindowOf(book.Snapshot("SOLUSDT")!, 1).BuyShare, Is.EqualTo((decimal?)share));
    }

    /// <summary>
    ///     Task 1.2: spec pair-windows «Изменение OI в окне» — «OI вырос»: the last point to the last point not later than the
    ///     start of the window, in coins.
    /// </summary>
    [Test]
    public void The_change_of_open_interest_is_from_the_last_point_not_later_than_the_start_of_the_window()
    {
        MarketBook book = Book(At(14, 37));
        book.Apply(Minute("SOLUSDT", At(10, 36), open: 230, close: 230));
        book.Apply(Minute("SOLUSDT", At(14, 36), open: 238, close: 238));
        book.Apply(Interest(At(10, 30), 4_000_000));
        book.Apply(Interest(At(10, 37), 4_622_000));
        book.Apply(Interest(At(10, 40), 9_000_000));
        book.Apply(Interest(At(14, 35), 4_784_000));

        decimal? change = WindowOf(book.Snapshot("SOLUSDT")!, 4).OpenInterestChange;

        Assert.That(change, Is.EqualTo((4_784_000m / 4_622_000m) - 1));
        Assert.That(Math.Round(change!.Value, 3), Is.EqualTo(0.035m), "+3.5 %");
    }

    /// <summary>
    ///     Task 1.2: «OI раньше не известен» — points of the last 3 hours only give the window of 1 hour and none longer.
    /// </summary>
    [Test]
    public void Without_points_of_open_interest_before_a_window_its_change_is_empty()
    {
        DateTimeOffset last = At(14, 36);
        MarketBook book = Book(last.AddMinutes(1));
        for (DateTimeOffset minute = last.AddHours(-25).AddMinutes(1); minute <= last; minute = minute.AddMinutes(1))
        {
            book.Apply(Minute("SOLUSDT", minute, open: 100, close: 100));
        }

        for (DateTimeOffset point = last.AddHours(-3); point <= last; point = point.AddMinutes(5))
        {
            book.Apply(Interest(point, 1_000 + (point - last.AddHours(-3)).Minutes));
        }

        MarketPair pair = book.Snapshot("SOLUSDT")!;

        Assert.That(WindowOf(pair, 1).OpenInterestChange, Is.Not.Null);
        Assert.That(pair.Windows.Where(window => window.Minutes >= 240).Select(window => window.OpenInterestChange), Is.All.Null);
    }

    /// <summary>
    ///     Task 1.2: «Сканер только запустился» — the first point 4 minutes after the start of the window of 24 hours is the
    ///     point of its start; one 16 minutes after is too late.
    /// </summary>
    [TestCase(4, true)]
    [TestCase(15, true)]
    [TestCase(16, false)]
    public void Right_after_the_start_the_open_interest_of_a_day_is_counted_from_its_first_point(int late, bool counted)
    {
        DateTimeOffset last = At(14, 36);
        DateTimeOffset start = last.AddMinutes(1).AddHours(-24);
        MarketBook book = Book(last.AddMinutes(1));
        book.Apply(Minute("SOLUSDT", last.AddHours(-24), open: 100, close: 100));
        book.Apply(Minute("SOLUSDT", last, open: 100, close: 100));
        book.Apply(Interest(start.AddMinutes(late), 4_000_000));
        book.Apply(Interest(start.AddMinutes(late + 1), 9_000_000));
        book.Apply(Interest(last, 4_200_000));

        Assert.That(WindowOf(book.Snapshot("SOLUSDT")!, 24).OpenInterestChange, Is.EqualTo(counted ? 0.05m : null));
    }

    /// <summary>
    ///     Task 7.1: «Лента OI отстала» — the windows end at 14:37 and the last point came at 12:30: no window has a change of
    ///     open interest; a point 15 minutes before the end is still fresh. Change redesign-pair-page, review of group 4: the
    ///     windows of 5 and 15 minutes hold no point of 14:22, so they have no change.
    /// </summary>
    [TestCase(127, false)]
    [TestCase(15, true)]
    public void A_stale_feed_of_open_interest_leaves_every_window_without_its_change(int minutesOld, bool counted)
    {
        DateTimeOffset last = At(14, 36);
        DateTimeOffset end = last.AddMinutes(1);
        MarketBook book = Book(end);
        book.Apply(Minute("SOLUSDT", last.AddHours(-24), open: 100, close: 100));
        book.Apply(Minute("SOLUSDT", last, open: 100, close: 100));
        for (DateTimeOffset point = end.AddHours(-25); point <= end.AddMinutes(-minutesOld); point = point.AddMinutes(5))
        {
            book.Apply(Interest(point, 1_000));
        }

        book.Apply(Interest(end.AddMinutes(-minutesOld), 1_100));

        MarketPair pair = book.Snapshot("SOLUSDT")!;

        Assert.That(pair.Windows.Select(window => window.OpenInterestChange is not null), Is.EqualTo(pair.Windows.Select(window => counted && window.Minutes > minutesOld)));
    }

    /// <summary>
    ///     Task 1.2: spec pair-windows «Выплаты фандинга в окне» — «Три выплаты за сутки»: the payments after the start of the
    ///     window and not later than its end.
    /// </summary>
    [Test]
    public void The_funding_of_a_day_sums_the_payments_in_the_window()
    {
        DateTimeOffset last = At(14, 36);
        MarketBook book = Book(last.AddMinutes(1));
        book.Apply(Minute("SOLUSDT", last.AddHours(-24), open: 100, close: 100));
        book.Apply(Minute("SOLUSDT", last, open: 100, close: 100));
        book.Apply(Payment(At(8, 0).AddDays(-1), 0.0100m));
        book.Apply(Payment(last.AddMinutes(1).AddHours(-24), 0.0100m));
        book.Apply(Payment(At(16, 0).AddDays(-1), 0.000080m));
        book.Apply(Payment(At(0, 0), 0.000148m));
        book.Apply(Payment(At(8, 0), 0.000184m));

        Assert.That(WindowOf(book.Snapshot("SOLUSDT")!, 24).FundingSum, Is.EqualTo(0.000412m), "+0.0412 %; the payment at the start of the window is not in it");
    }

    /// <summary>
    ///     Task 1.2: «В окне нет выплаты» — the window of 1 hour from 13:37 to 14:37 after the payment of 08:00 sums 0.
    /// </summary>
    [Test]
    public void A_window_without_a_payment_has_a_funding_of_zero()
    {
        DateTimeOffset last = At(14, 36);
        MarketBook book = Book(last.AddMinutes(1));
        book.Apply(Minute("SOLUSDT", last.AddHours(-1), open: 100, close: 100));
        book.Apply(Minute("SOLUSDT", last, open: 100, close: 100));
        book.Apply(Payment(At(8, 0), 0.000184m));
        book.Apply(Payment(At(16, 0), 0.000200m));

        Assert.That(WindowOf(book.Snapshot("SOLUSDT")!, 1).FundingSum, Is.EqualTo(0m));
    }

    private static MarketBook Book(DateTimeOffset now)
    {
        return new MarketBook(new FakeTimeProvider(now), TimeSpan.FromSeconds(15));
    }

    private static DateTimeOffset Time(string clock)
    {
        string[] parts = clock.Split(':');
        return At(int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
    }

    private static DateTimeOffset At(int hour, int minute)
    {
        return new DateTimeOffset(Ten.Date, TimeSpan.Zero).AddHours(hour).AddMinutes(minute);
    }

    private static PairWindow WindowOf(MarketPair pair, int hours)
    {
        return pair.Windows.Single(window => window.Minutes == hours * 60);
    }

    private static LivePoint Interest(DateTimeOffset time, decimal coins)
    {
        return new LivePoint(LivePointKind.OpenInterest, "SOLUSDT", time, coins);
    }

    private static LivePoint Payment(DateTimeOffset time, decimal rate)
    {
        return new LivePoint(LivePointKind.FundingPayment, "SOLUSDT", time, rate);
    }

    private static LiveMinute Minute(string symbol, DateTimeOffset at, decimal open, decimal close, decimal volume = 1)
    {
        return new LiveMinute(symbol, at, open, Math.Max(open, close) + 1, Math.Min(open, close) - 1, close, volume, volume * close);
    }
}
