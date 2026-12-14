using ProfitFox.Application.Queries.MarketData;
using ProfitFox.Domain.Services.MarketData;
using ProfitFox.Domain.Services.Positions;
using ProfitFox.Domain.Services.Runs;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.Positions;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

namespace ProfitFox.Tests.Unit.Application.Queries.MarketData;

/// <summary>
///     Change add-moex-shares, task 4.2: spec market-history «История акции без фандинга и OI», «Покрытие акции по
///     расписанию» and «Расписание в хэше прочитанного» — the history of a share is its candles and its minutes of the main
///     session, judged by the coverage only in the session of the days the calendar knows.
/// </summary>
public sealed class MarketHistoryShareTests
{
    // Monday 2026-01-05, where the fake history starts.
    private static readonly DateOnly Monday = DateOnly.FromDateTime(FakeHistorySource.CoveredFrom.UtcDateTime);

    private static readonly DateTimeOffset PeriodEnd = FakeHistorySource.CoveredFrom.AddDays(30);

    private static readonly TradingCalendar Calendar = Calendar(Monday, Monday.AddDays(30));

    private static readonly TradeCosts Costs = TradeCosts.Default with { Funding = false };

    [Test]
    public async Task Only_the_candles_of_a_share_are_read_and_no_payments_or_points()
    {
        var source = new FakeHistorySource();
        MarketHistory history = History(source);

        HistoryRead<HistoryCandle> candles = await history.CandlesOfShare("sber", Calendar, TimeSpan.FromHours(4), FakeHistorySource.CoveredFrom, PeriodEnd, CancellationToken.None);
        await history.MinutesOfShare("sber", Calendar, Msk(Monday, 18, 30), Msk(Monday.AddDays(1), 10, 20), CancellationToken.None);

        Assert.That(source.Reads.Select(read => read.Feed).Distinct(), Is.EqualTo(new[] { "candles" }));
        Assert.That(candles.Items.Select(candle => candle.OpenTime).Take(3), Is.EqualTo(new[] { Msk(Monday, 10), Msk(Monday, 14), Msk(Monday, 18) }), "the candles of 4h of the session");
    }

    [Test]
    public async Task The_path_of_a_trade_over_the_night_has_the_minutes_of_both_sessions_and_none_of_the_night()
    {
        HistoryRead<HistoryCandle> minutes = await History(new FakeHistorySource()).MinutesOfShare("sber", Calendar, Msk(Monday, 18, 30), Msk(Monday.AddDays(1), 10, 20), CancellationToken.None);

        DateTimeOffset[] opens = [.. minutes.Items.Select(minute => minute.OpenTime)];
        Assert.That(opens, Has.Length.EqualTo(30 + 20));
        Assert.That(opens[0], Is.EqualTo(Msk(Monday, 18, 30)));
        Assert.That(opens[29], Is.EqualTo(Msk(Monday, 18, 59)));
        Assert.That(opens[30], Is.EqualTo(Msk(Monday.AddDays(1), 10)));
        Assert.That(opens[^1], Is.EqualTo(Msk(Monday.AddDays(1), 10, 19)));
    }

    [Test]
    public async Task The_night_between_two_covered_sessions_is_not_a_hole()
    {
        // The service has nothing between the sessions; the night is not a hole in the history of a share.
        var source = new FakeHistorySource { Hole = new TimeRange(Msk(Monday, 19), Msk(Monday.AddDays(1), 10)) };
        DateTimeOffset from = Msk(Monday, 18);
        DateTimeOffset to = Msk(Monday.AddDays(1), 13, 5);
        MinutePath path = await Path(source, from, to);

        CycleOutcome outcome = CycleRun.Simulate(path, from, new TradePlan(TradeSide.Long, to - from), Costs, 100);

        Assert.That(outcome.Status, Is.EqualTo(TradeStatus.Ok));
    }

    [Test]
    public async Task A_trade_through_a_day_without_a_schedule_is_left_out_on_coverage()
    {
        var calendar = new TradingCalendar([Session(Monday), Session(Monday.AddDays(2))]);
        DateTimeOffset from = Msk(Monday, 18);
        DateTimeOffset to = Msk(Monday.AddDays(2), 11);
        HistoryRead<HistoryCandle> minutes = await History(new FakeHistorySource()).MinutesOfShare("sber", calendar, from, to, CancellationToken.None);
        MinutePath path = MinutePaths.Build(from, to, minutes, new HistoryRead<HistoryPayment>([], []), calendar);

        CycleOutcome outcome = CycleRun.Simulate(path, from, new TradePlan(TradeSide.Long, to - from), Costs, 100);

        Assert.That(outcome.Status, Is.EqualTo(TradeStatus.Coverage));
    }

    [Test]
    public async Task A_covered_minute_of_the_session_without_a_candle_is_a_minute_without_trades()
    {
        // 11:07 has no candle, but the service covers it.
        DateTimeOffset quiet = Msk(Monday, 11, 7);
        HistoryRead<HistoryCandle> minutes = await History(new FakeHistorySource()).MinutesOfShare("sber", Calendar, Msk(Monday, 11), Msk(Monday, 12), CancellationToken.None);
        minutes = minutes with { Items = [.. minutes.Items.Where(minute => minute.OpenTime != quiet)] };
        MinutePath path = MinutePaths.Build(Msk(Monday, 11), Msk(Monday, 12), minutes, new HistoryRead<HistoryPayment>([], []), Calendar);

        CycleOutcome outcome = CycleRun.Simulate(path, quiet, new TradePlan(TradeSide.Long, TimeSpan.FromMinutes(30)), Costs, 100);

        Assert.That(outcome.Status, Is.EqualTo(TradeStatus.Ok));
        Assert.That(outcome.Fills[0].Moment, Is.EqualTo(quiet.AddMinutes(1)), "the entry is at the first minute with trades");
    }

    [Test]
    public async Task A_changed_end_of_trading_of_a_day_changes_the_hash_of_a_run_of_shares()
    {
        string before = await Hash(Calendar);
        var changed = new TradingCalendar([.. Calendar.Days.Select(day => day.Date == Monday.AddDays(3) ? Session(day.Date, "10:00", "18:40", "18:50") : day)]);

        string after = await Hash(changed);
        string again = await Hash(Calendar);

        Assert.That(after, Is.Not.EqualTo(before));
        Assert.That(again, Is.EqualTo(before));
    }

    private static async Task<string> Hash(TradingCalendar calendar)
    {
        using var hash = new HistoryHash();
        var history = new MarketHistory(new FakeHistorySource(), PeriodEnd, hash, TimeProvider.System);
        history.AddCalendar(calendar, FakeHistorySource.CoveredFrom, PeriodEnd);
        await history.CandlesOfShare("sber", calendar, TimeSpan.FromHours(1), FakeHistorySource.CoveredFrom, PeriodEnd, CancellationToken.None);
        return hash.Result();
    }

    private static async Task<MinutePath> Path(FakeHistorySource source, DateTimeOffset from, DateTimeOffset to)
    {
        HistoryRead<HistoryCandle> minutes = await History(source).MinutesOfShare("sber", Calendar, from, to, CancellationToken.None);
        return MinutePaths.Build(from, to, minutes, new HistoryRead<HistoryPayment>([], []), Calendar);
    }

    private static MarketHistory History(FakeHistorySource source)
    {
        return new MarketHistory(source, PeriodEnd, new HistoryHash(), TimeProvider.System);
    }
}
