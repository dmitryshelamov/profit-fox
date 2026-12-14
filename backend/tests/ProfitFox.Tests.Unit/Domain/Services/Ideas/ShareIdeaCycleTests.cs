using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Ideas.Enums;
using ProfitFox.Domain.Services.Ideas;
using ProfitFox.Domain.ValueObjects.Execution;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

namespace ProfitFox.Tests.Unit.Domain.Services.Ideas;

/// <summary>
///     Change add-moex-ideas, task 3.2: spec strategy-ideas «Срок идеи по акции», «Итог идеи по акции» and «Результат сейчас
///     при закрытых торгах» on the cycle of an idea of a share. The schedule is that of the main session since 2026-09-14:
///     09:00–18:55 of Moscow with the closing auction to 19:00, Saturday and Sunday without a session.
/// </summary>
public sealed class ShareIdeaCycleTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);
    private static readonly DateOnly Tuesday = Monday.AddDays(1);
    private static readonly DateOnly Friday = Monday.AddDays(4);
    private static readonly DateOnly NextMonday = Monday.AddDays(7);
    private static readonly TradingCalendar Calendar = new TradingCalendar(Weekdays(Monday.AddDays(-7), Monday.AddDays(14), start: "09:00"));
    private static readonly TradeCosts Costs = TradeCosts.For(Exchange.TInvest, ShareCosts.Default);

    [Test]
    public void Half_of_the_time_by_the_close_leaves_two_hours_of_trading_and_the_end_is_on_Tuesday()
    {
        Idea idea = Share(Msk(Monday, 16, 55));

        Assert.That(idea.Until, Is.EqualTo(Msk(Tuesday, 11)), "two hours to 18:55, two more from 09:00");
        Assert.That(IdeaCycle.Left(idea, Calendar, Msk(Monday, 23)), Is.EqualTo(TimeSpan.FromHours(2)));
        Assert.That(IdeaCycle.Left(idea, Calendar, Msk(Tuesday, 8)), Is.EqualTo(TimeSpan.FromHours(2)), "the time stands at night");
        Assert.That(IdeaCycle.Left(idea, Calendar, Msk(Tuesday, 10)), Is.EqualTo(TimeSpan.FromHours(1)));
        Assert.That(IdeaCycle.Left(idea, Calendar, Msk(Tuesday, 12)), Is.EqualTo(TimeSpan.Zero));
    }

    [Test]
    public void Without_stop_or_target_the_idea_leaves_by_its_time_on_the_next_day()
    {
        Idea idea = Share(Msk(Monday, 16, 55));
        Walk(idea, Msk(Monday, 16, 55), Msk(Monday, 19), price: 300);
        Walk(idea, Msk(Tuesday, 9), Msk(Tuesday, 11), price: 301);

        Assert.That(IdeaCycle.ShareTimeUp(idea, Calendar, after: null, sessionOver: false), Is.True);
        IdeaCycle.Close(idea, Costs);

        Assert.That((idea.State, idea.ExitTime, idea.ExitReason, idea.ExitRaw), Is.EqualTo((IdeaState.Closed, (DateTimeOffset?)Msk(Tuesday, 11), ExitReason.Time, (double?)301.0)));
    }

    [Test]
    public void From_Friday_evening_the_time_goes_on_from_the_open_of_Monday()
    {
        Idea idea = Share(Msk(Friday, 18));

        Assert.That(idea.Until, Is.EqualTo(Msk(NextMonday, 12, 5)));
        Assert.That(IdeaCycle.Left(idea, Calendar, Msk(Friday.AddDays(1), 12)), Is.EqualTo(new TimeSpan(3, 5, 0)), "on Saturday");
    }

    [Test]
    public void A_schedule_that_does_not_reach_the_end_gives_the_time_left_and_no_end()
    {
        var shortCalendar = new TradingCalendar(Weekdays(Monday, Monday.AddDays(5), start: "09:00"));
        Idea idea = Share(Msk(Monday, 12), after: TimeSpan.FromHours(4 * 24), calendar: shortCalendar);

        Assert.That(idea.Until, Is.Null, "the end is past Friday, the last day known");
        Assert.That(IdeaCycle.Left(idea, shortCalendar, Msk(Monday, 13)), Is.EqualTo(TimeSpan.FromHours(95)));
        Assert.That(IdeaCycle.Minute(idea, Minute(Msk(Monday, 12), 300, 300, 300, 300), Costs, shortCalendar), Is.False, "the cycle goes on without an end");
        Assert.That(IdeaCycle.ShareTimeUp(idea, shortCalendar, after: null, sessionOver: true), Is.False, "without an end the time is not up");

        IdeaCycle.Settle(idea, Calendar);

        Assert.That(idea.Until, Is.EqualTo(Calendar.Add(Msk(Monday, 12), TimeSpan.FromHours(96))), "the schedule read again reaches it");
    }

    [Test]
    public void A_gap_through_the_stop_in_the_morning_leaves_at_the_open()
    {
        Idea idea = Share(Msk(Monday, 16, 55), stop: 0.02);
        IdeaCycle.Minute(idea, Minute(Msk(Monday, 16, 55), 300, 300, 300, 300), Costs, Calendar);
        Walk(idea, Msk(Monday, 16, 56), Msk(Monday, 19), price: 296);

        bool ended = IdeaCycle.Minute(idea, Minute(Msk(Tuesday, 9), 290, 291, 289, 290.5m), Costs, Calendar);

        Assert.That(ended, Is.True);
        Assert.That((idea.ExitTime, idea.ExitReason, idea.ExitRaw), Is.EqualTo(((DateTimeOffset?)Msk(Tuesday, 9), ExitReason.Stop, (double?)290.0)), "at the open, below the stop");
    }

    [Test]
    public void A_short_that_held_over_a_night_pays_the_fee_of_the_night()
    {
        Idea paid = ShortOverNight(Costs);
        Idea free = ShortOverNight(Costs with { ShortNightFee = 0 });

        Assert.That(paid.ExitReason, Is.EqualTo(ExitReason.Target));
        Assert.That(free.Result - paid.Result, Is.EqualTo(0.0007).Within(1e-12));
    }

    [Test]
    public void The_sum_of_an_idea_of_a_share_is_in_roubles()
    {
        Idea idea = Share(Msk(Monday, 12), size: 10_000, target: 0.012, side: EntrySide.Long);
        IdeaCycle.Minute(idea, Minute(Msk(Monday, 12), 300, 300, 300, 300), Costs with { Slippage = 0, TakerFee = 0, MakerFee = 0 }, Calendar);
        IdeaCycle.Minute(idea, Minute(Msk(Monday, 12, 1), 301, 304, 301, 303), Costs with { Slippage = 0, TakerFee = 0, MakerFee = 0 }, Calendar);

        IdeaCycle.Close(idea, Costs with { Slippage = 0, TakerFee = 0, MakerFee = 0 });

        Assert.That(idea.Result, Is.EqualTo(0.012).Within(1e-12));
        Assert.That(idea.ResultRub, Is.EqualTo(120).Within(1e-9));
        Assert.That(idea.ResultUsdt, Is.Null);
        Assert.That(idea.Currency, Is.EqualTo("RUB"));
    }

    [Test]
    public void A_minute_of_the_closing_auction_is_no_entry()
    {
        Idea idea = Share(Msk(Monday, 18, 50), after: TimeSpan.FromHours(1));

        IdeaCycle.Minute(idea, Minute(Msk(Monday, 18, 56), 300, 300, 300, 300), Costs, Calendar);
        IdeaCycle.Minute(idea, Minute(Msk(Tuesday, 9), 302, 302, 302, 302), Costs, Calendar);

        Assert.That((idea.EntryRaw, idea.EntryTime), Is.EqualTo(((double?)302.0, (DateTimeOffset?)Msk(Tuesday, 9))));
    }

    [Test]
    public void Without_a_trade_in_the_session_of_the_end_before_it_the_idea_leaves_at_the_first_trade_after_it()
    {
        Idea idea = Share(Msk(Monday, 16, 55));
        Walk(idea, Msk(Monday, 16, 55), Msk(Monday, 19), price: 300);

        Assert.That(IdeaCycle.ShareTimeUp(idea, Calendar, after: null, sessionOver: false), Is.False, "waits for a trade after the end");
        Assert.That(IdeaCycle.ShareTimeUp(idea, Calendar, Minute(Msk(Tuesday, 11, 3), 299, 299, 299, 299), sessionOver: false), Is.True);
        IdeaCycle.Close(idea, Costs);

        Assert.That((idea.ExitTime, idea.ExitReason, idea.ExitRaw), Is.EqualTo(((DateTimeOffset?)Msk(Tuesday, 11, 3), ExitReason.Time, (double?)299.0)));
    }

    [Test]
    public void Without_any_trade_after_the_end_in_its_session_the_idea_is_excluded()
    {
        Idea idea = Share(Msk(Monday, 16, 55));
        Walk(idea, Msk(Monday, 16, 55), Msk(Monday, 19), price: 300);

        IdeaCycle.ShareTimeUp(idea, Calendar, after: null, sessionOver: true);

        Assert.That((idea.State, idea.Excluded), Is.EqualTo((IdeaState.Excluded, IdeaCycle.NoTrade)));
    }

    // A short of SBER at 12:00 of Monday held over the night to its target on Tuesday at 10:00.
    private static Idea ShortOverNight(TradeCosts costs)
    {
        Idea idea = Share(Msk(Monday, 12), side: EntrySide.Short, target: 0.01, after: TimeSpan.FromHours(8));
        IdeaCycle.Minute(idea, Minute(Msk(Monday, 12), 300, 300, 300, 300), costs, Calendar);
        Walk(idea, Msk(Monday, 12, 1), Msk(Monday, 19), price: 299);
        IdeaCycle.Minute(idea, Minute(Msk(Tuesday, 10), 298, 298, 296, 297), costs, Calendar);
        IdeaCycle.Close(idea, costs);
        return idea;
    }

    private static void Walk(Idea idea, DateTimeOffset from, DateTimeOffset to, decimal price)
    {
        for (DateTimeOffset minute = from; minute < to; minute = minute.AddMinutes(1))
        {
            IdeaCycle.Minute(idea, Minute(minute, price, price, price, price), Costs, Calendar);
        }
    }

    private static Idea Share(
        DateTimeOffset moment,
        TimeSpan? after = null,
        double? stop = null,
        double? target = null,
        EntrySide side = EntrySide.Long,
        decimal size = 1000,
        TradingCalendar? calendar = null)
    {
        TimeSpan time = after ?? TimeSpan.FromHours(4);
        return new Idea
        {
            Id = Guid.NewGuid(),
            StrategyId = Guid.NewGuid(),
            StrategyName = "breakout-long",
            StrategyVersion = 7,
            Timeframe = TimeSpan.FromHours(1),
            Symbol = "SBER",
            Exchange = Exchange.TInvest,
            Side = side,
            Moment = moment,
            Size = size,
            After = time,
            Until = (calendar ?? Calendar).Add(moment, time),
            Stop = stop,
            Target = target,
            CandleClose = 300
        };
    }

    private static ClosedCandle Minute(DateTimeOffset open, decimal first, decimal high, decimal low, decimal close)
    {
        return new ClosedCandle(open, open.AddMinutes(1), first, high, low, close, 1);
    }
}
