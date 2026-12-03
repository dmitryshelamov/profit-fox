using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Ports.MarketData.Feed;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Tests.Unit.Application.Services.Market;

/// <summary>
///     Change add-pump-events, task 1.3: the rule of the pump on a real <see cref="MarketBook" /> (spec pump-events «Событие
///     „памп“», «Окно пампа без дыр», «Пауза между событиями», «События при догоне», «Границы настроек пампа» — «Без условия
///     оборота», «Новые настройки и события»). A minute is named by its close, as the spec names it: the minute «closed at
///     16:00» opens at 15:59.
/// </summary>
public sealed class PumpDetectorTests
{
    private const string Fight = "FIGHTUSDT";
    private static readonly DateTimeOffset Day = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Nine = Day.AddHours(9);
    private static readonly DateTimeOffset TenClose = Day.AddHours(10);
    private static readonly DateTimeOffset Sixteen = Day.AddHours(16);

    // Spec «Рост 34 %».
    [Test]
    public void A_rise_of_34_percent_with_2_100_000_USDT_over_6_hours_is_a_pump()
    {
        var rig = new Rig();
        rig.Flat(Fight, Nine, Sixteen.AddMinutes(-1), 0.00300m, turnover: 5_000);
        PumpEvent? pump = rig.Look(Fight, Sixteen, 0.00402m, turnover: 2_100_000 - (359 * 5_000));

        Assert.That(pump, Is.EqualTo(new PumpEvent(Fight, Sixteen, 0.00402m, 0.00402m / 0.00300m - 1, 2_100_000)));
        Assert.That(decimal.Round(pump!.Rise, 2), Is.EqualTo(0.34m));
    }

    // Spec «Рост 29 %».
    [Test]
    public void A_rise_of_29_percent_is_no_pump()
    {
        var rig = new Rig();
        rig.Flat(Fight, Nine, Sixteen.AddMinutes(-1), 0.00300m, turnover: 10_000);

        Assert.That(rig.Look(Fight, Sixteen, 0.00387m, turnover: 10_000), Is.Null);
    }

    // Spec «Мал оборот».
    [Test]
    public void A_rise_of_40_percent_on_450_000_USDT_is_no_pump()
    {
        var rig = new Rig();
        rig.Flat(Fight, Nine, Sixteen.AddMinutes(-1), 0.00300m, turnover: 1_250);

        Assert.That(rig.Look(Fight, Sixteen, 0.00420m, turnover: 450_000 - (359 * 1_250)), Is.Null);
    }

    // Spec «Окно назад сделок не было».
    [Test]
    public void Without_trades_a_window_ago_the_rise_is_counted_from_the_last_minute_with_trades_before()
    {
        var rig = new Rig();
        rig.Flat(Fight, Nine, TenClose.AddMinutes(-8), 0.00300m, turnover: 10_000);
        rig.Flat(Fight, TenClose.AddMinutes(-7), TenClose, 0.00350m, turnover: 0, volume: 0);
        rig.Flat(Fight, TenClose.AddMinutes(1), Sixteen.AddMinutes(-1), 0.00300m, turnover: 10_000);

        PumpEvent? pump = rig.Look(Fight, Sixteen, 0.00402m, turnover: 10_000);

        Assert.That(pump?.Rise, Is.EqualTo(0.00402m / 0.00300m - 1), "from 0.00300 of the minute closed at 09:52");
    }

    // Spec «Минута без сделок».
    [Test]
    public void A_minute_without_trades_raises_nothing()
    {
        var rig = new Rig();
        rig.Flat(Fight, Nine, Sixteen.AddMinutes(-1), 0.00300m, turnover: 10_000);

        Assert.That(rig.Look(Fight, Sixteen, 0.00402m, turnover: 0, volume: 0), Is.Null);
    }

    // Spec «Не крипта».
    [Test]
    public void A_pair_of_the_kind_stocks_and_a_share_of_MOEX_raise_nothing()
    {
        var rig = new Rig();
        rig.Flat("TSLAUSDT", Nine, Sixteen.AddMinutes(-1), 300m, turnover: 20_000);
        rig.Flat("SBER", Nine, Sixteen.AddMinutes(-1), 300m, turnover: 20_000);

        Assert.Multiple(() =>
        {
            Assert.That(rig.Look("TSLAUSDT", Sixteen, 405m, turnover: 5_000_000), Is.Null, "stocks");
            Assert.That(rig.Look("SBER", Sixteen, 405m, turnover: 5_000_000), Is.Null, "a share of MOEX");
        });
    }

    // Spec «Пара моложе окна».
    [Test]
    public void A_pair_younger_than_the_window_raises_nothing()
    {
        var rig = new Rig();
        rig.Flat("BTCUSDT", Nine, Sixteen, 90_000m, turnover: 1_000_000);
        rig.Flat(Fight, Day.AddHours(12), Sixteen.AddMinutes(-1), 0.00300m, turnover: 50_000);

        Assert.That(rig.Look(Fight, Sixteen, 0.00540m, turnover: 50_000), Is.Null);
    }

    // Spec «Дыра ленты».
    [Test]
    public void A_hole_of_the_feed_in_the_window_raises_nothing()
    {
        var rig = new Rig();
        rig.Flat(Fight, Nine, Day.AddHours(12), 0.00300m, turnover: 10_000);
        rig.Book.Apply(new FeedGap(FeedNames.Minutes, Day.AddHours(12), Day.AddHours(12).AddMinutes(40)));
        rig.Flat(Fight, Day.AddHours(12).AddMinutes(41), Sixteen.AddMinutes(-1), 0.00300m, turnover: 10_000);

        Assert.That(rig.Look(Fight, Sixteen, 0.00402m, turnover: 10_000), Is.Null);
    }

    // Spec «После дыры прошло окно».
    [Test]
    public void Once_a_window_passed_after_the_hole_the_pump_is_raised()
    {
        var rig = new Rig();
        DateTimeOffset end = Day.AddHours(12).AddMinutes(40);
        DateTimeOffset close = Day.AddHours(18).AddMinutes(45);
        rig.Flat(Fight, Nine, Day.AddHours(12), 0.00300m, turnover: 10_000);
        rig.Book.Apply(new FeedGap(FeedNames.Minutes, Day.AddHours(12), end));
        rig.Flat(Fight, end.AddMinutes(1), close.AddMinutes(-1), 0.00300m, turnover: 10_000);

        Assert.That(rig.Look(Fight, close, 0.00402m, turnover: 10_000)?.Moment, Is.EqualTo(close));
    }

    // Spec «Рост держится».
    [Test]
    public void A_rise_that_holds_the_next_minute_raises_no_second_event()
    {
        var rig = new Rig();
        rig.Flat(Fight, Nine, Sixteen.AddMinutes(-1), 0.00300m, turnover: 10_000);
        Assert.That(rig.Look(Fight, Sixteen, 0.00402m, turnover: 10_000), Is.Not.Null);

        Assert.That(rig.Look(Fight, Sixteen.AddMinutes(1), 0.00408m, turnover: 10_000), Is.Null);
    }

    // Spec «Через двое суток».
    [Test]
    public void Two_days_after_an_event_with_a_pause_of_72_hours_no_new_one()
    {
        var rig = new Rig();
        rig.Detector.Remember([new PumpEvent(Fight, new DateTimeOffset(2026, 11, 29, 16, 0, 0, TimeSpan.Zero), 0.003m, 0.34m, 1_000_000)]);
        var close = new DateTimeOffset(2026, 12, 1, 17, 0, 0, TimeSpan.Zero);
        rig.Flat(Fight, close.AddHours(-7), close.AddMinutes(-1), 0.00300m, turnover: 10_000);

        Assert.That(rig.Look(Fight, close, 0.00402m, turnover: 10_000), Is.Null);
    }

    // Spec «Через трое суток».
    [Test]
    public void Three_days_after_an_event_with_a_pause_of_72_hours_a_second_one()
    {
        var rig = new Rig();
        rig.Detector.Remember([new PumpEvent(Fight, new DateTimeOffset(2026, 11, 29, 16, 0, 0, TimeSpan.Zero), 0.003m, 0.34m, 1_000_000)]);
        var close = new DateTimeOffset(2026, 12, 2, 17, 0, 0, TimeSpan.Zero);
        rig.Flat(Fight, close.AddHours(-7), close.AddMinutes(-1), 0.00300m, turnover: 10_000);

        Assert.That(rig.Look(Fight, close, 0.00402m, turnover: 10_000)?.Moment, Is.EqualTo(close));
    }

    // Spec «Повтор минуты»: after a restart the detector knows the event from the database.
    [Test]
    public void The_minute_of_an_event_told_again_after_a_restart_raises_nothing()
    {
        var before = new Rig();
        before.Flat(Fight, Nine, Sixteen.AddMinutes(-1), 0.00300m, turnover: 10_000);
        PumpEvent raised = before.Look(Fight, Sixteen, 0.00402m, turnover: 10_000)!;

        var after = new Rig();
        after.Detector.Remember([raised]);
        IReadOnlyList<PumpEvent> again = after.Flat(Fight, Nine, Sixteen.AddMinutes(-1), 0.00300m, turnover: 10_000);

        Assert.That(again.Append(after.Look(Fight, Sixteen, 0.00402m, turnover: 10_000)!).OfType<PumpEvent>(), Is.Empty);
    }

    // Spec «Минуты до события пришли снова».
    [Test]
    public void A_minute_of_the_catch_up_before_a_known_event_raises_nothing()
    {
        var rig = new Rig();
        rig.Detector.Remember([new PumpEvent(Fight, Sixteen, 0.00402m, 0.34m, 3_600_000)]);
        rig.Flat(Fight, Nine, Sixteen.AddMinutes(-3), 0.00300m, turnover: 10_000);

        Assert.That(rig.Look(Fight, Sixteen.AddMinutes(-2), 0.00402m, turnover: 10_000), Is.Null, "the minute closed at 15:58");
    }

    // Spec «Без условия оборота».
    [Test]
    public void With_a_turnover_of_0_a_rise_on_40_000_USDT_is_a_pump()
    {
        var rig = new Rig();
        rig.Detector.Use(PumpSettings.Default with { TurnoverUsdt = 0 });
        rig.Flat(Fight, Nine, Sixteen.AddMinutes(-1), 0.00300m, turnover: 100);

        PumpEvent? pump = rig.Look(Fight, Sixteen, 0.00402m, turnover: 40_000 - (359 * 100));

        Assert.That(pump?.Turnover, Is.EqualTo(40_000m));
    }

    // Spec «Порог подняли».
    [Test]
    public void With_the_rise_raised_to_50_percent_a_rise_of_34_is_no_pump()
    {
        var rig = new Rig();
        rig.Flat(Fight, Nine, Sixteen.AddMinutes(-3), 0.00300m, turnover: 10_000);
        rig.Detector.Use(PumpSettings.Default with { RisePercent = 50 });
        rig.Flat(Fight, Sixteen.AddMinutes(-2), Sixteen.AddMinutes(-1), 0.00300m, turnover: 10_000);

        Assert.That(rig.Look(Fight, Sixteen, 0.00402m, turnover: 10_000), Is.Null);
    }

    // Spec «Порог опустили».
    [Test]
    public void With_the_rise_lowered_to_20_percent_a_rise_of_24_is_a_pump()
    {
        var rig = new Rig();
        rig.Flat(Fight, Nine, Sixteen.AddMinutes(-3), 0.00300m, turnover: 10_000);
        rig.Detector.Use(PumpSettings.Default with { RisePercent = 20 });
        rig.Flat(Fight, Sixteen.AddMinutes(-2), Sixteen.AddMinutes(-1), 0.00300m, turnover: 10_000);

        Assert.That(rig.Look(Fight, Sixteen, 0.00372m, turnover: 10_000)?.Rise, Is.EqualTo(0.24m));
    }

    // Review of add-pump-events, task 9.2 (spec «Новые настройки и события»): the settings act on the minutes closed after
    // their save, so a minute of the catch-up closed before it — or at it — raises nothing by them.
    [Test]
    public void A_minute_closed_before_the_save_of_the_settings_raises_nothing_and_the_first_after_it_does()
    {
        var rig = new Rig();
        rig.Detector.Use(PumpSettings.Default with { RisePercent = 20, SavedAt = Sixteen });
        rig.Flat(Fight, Nine, Sixteen.AddMinutes(-2), 0.00300m, turnover: 10_000);

        Assert.That(rig.Look(Fight, Sixteen.AddMinutes(-1), 0.00372m, turnover: 10_000), Is.Null);
        Assert.That(rig.Look(Fight, Sixteen, 0.00372m, turnover: 10_000), Is.Null);
        Assert.That(rig.Look(Fight, Sixteen.AddMinutes(1), 0.00372m, turnover: 10_000)?.Moment, Is.EqualTo(Sixteen.AddMinutes(1)));
    }

    [Test]
    public void Settings_never_saved_act_on_every_minute()
    {
        var rig = new Rig();
        rig.Flat(Fight, Nine, Sixteen.AddMinutes(-1), 0.00300m, turnover: 10_000);

        Assert.That(PumpSettings.Default.SavedAt, Is.Null);
        Assert.That(rig.Look(Fight, Sixteen, 0.00402m, turnover: 10_000), Is.Not.Null);
    }

    // Spec «Детектор выключен».
    [Test]
    public void A_detector_switched_off_raises_nothing()
    {
        var rig = new Rig();
        rig.Detector.Use(PumpSettings.Default with { Enabled = false });
        rig.Flat(Fight, Nine, Sixteen.AddMinutes(-1), 0.00300m, turnover: 10_000);

        Assert.That(rig.Look(Fight, Sixteen, 0.00480m, turnover: 10_000), Is.Null);
    }

    [Test]
    public void A_window_of_24_hours_counts_the_rise_from_the_minute_a_day_ago()
    {
        var rig = new Rig();
        rig.Detector.Use(PumpSettings.Default with { WindowHours = 24 });
        DateTimeOffset dayAgo = Sixteen.AddDays(-1);
        rig.Flat(Fight, dayAgo.AddMinutes(-30), dayAgo, 0.00300m, turnover: 1_000);
        rig.Flat(Fight, dayAgo.AddMinutes(1), Sixteen.AddMinutes(-1), 0.00350m, turnover: 1_000);

        PumpEvent? pump = rig.Look(Fight, Sixteen, 0.00402m, turnover: 1_000);

        Assert.That(pump?.Rise, Is.EqualTo(0.00402m / 0.00300m - 1), "not 15 % from 0.00350 of six hours ago");
    }

    [Test]
    public void The_turnover_is_not_read_while_the_rise_is_below_the_threshold()
    {
        var rig = new Rig();
        rig.Flat(Fight, Nine, Sixteen, 0.00300m, turnover: 10_000);
        rig.Look(Fight, Sixteen.AddMinutes(1), 0.00387m, turnover: 10_000);

        Assert.That(rig.Detector.TurnoverReads, Is.Zero);

        rig.Look(Fight, Sixteen.AddMinutes(2), 0.00402m, turnover: 10_000);

        Assert.That(rig.Detector.TurnoverReads, Is.EqualTo(1));
    }

    // The book of FIGHTUSDT, BTCUSDT, TSLAUSDT (stocks) and the share SBER, and the detector with the default settings.
    private sealed class Rig
    {
        public Rig()
        {
            Book = new MarketBook(new FakeTimeProvider(Day.AddDays(1)), TimeSpan.FromSeconds(15));
            var sber = Instrument.ShareOf("sber", "SBER", new ShareTerms("uid-sber", "Сбер Банк", 10, 0.01m, ShortEnabled: true));
            Book.Apply(new MarketPairs([new Instrument("fight", Fight), new Instrument("btc", "BTCUSDT"), new Instrument("tsla", "TSLAUSDT", InstrumentKind.Stock)]) { Shares = [sber] });
        }

        public MarketBook Book { get; }

        public PumpDetector Detector { get; } = new PumpDetector();

        // The minutes closed from `from` to `to`, each told to the book and looked at; the events they raised.
        public IReadOnlyList<PumpEvent> Flat(string symbol, DateTimeOffset from, DateTimeOffset to, decimal close, decimal turnover, decimal volume = 1)
        {
            List<PumpEvent> raised = [];
            for (DateTimeOffset at = from; at <= to; at = at.AddMinutes(1))
            {
                if (Look(symbol, at, close, turnover, volume) is { } pump)
                {
                    raised.Add(pump);
                }
            }

            return raised;
        }

        // The minute closed at `close` told to the book and looked at.
        public PumpEvent? Look(string symbol, DateTimeOffset close, decimal price, decimal turnover, decimal volume = 1)
        {
            var minute = new LiveMinute(symbol, close.AddMinutes(-1), price, price, price, price, volume, turnover);
            Book.Apply(minute);
            return Detector.Look(Book, minute);
        }
    }
}