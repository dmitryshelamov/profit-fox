using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Calendars;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Unit.Domain.Services.Trades;

/// <summary>
///     Change edit-share-trade-stop-and-end, task 4.2 (design.md, decision 4; spec idea-trades «Срок сделки по акции
///     продлевается»): the end of a trade on a share is its own duration in trading time from the moment of the idea, the
///     duration of the idea until it is moved; the end comes once the main session traded that long, so the clock stands while
///     the exchange is closed.
/// </summary>
public sealed class ShareTradeEndTests
{
    private static readonly DateOnly Tuesday = new DateOnly(2026, 12, 1);

    // Weekdays with the main session 10:00–18:40.
    private static readonly TradingCalendar Calendar = new TradingCalendar(MoexDays.Weekdays(Tuesday.AddDays(-7), Tuesday.AddDays(14), "10:00", "18:40", "18:45"));

    // Spec «Плюс час торгового времени»: 2 h 43 min left, «+1 ч» — 3 h 43 min.
    [Test]
    public void An_hour_of_trading_time_more_leaves_an_hour_more()
    {
        DateTimeOffset now = MoexDays.Msk(Tuesday, 12);
        Trade trade = Opened(MoexDays.Msk(Tuesday, 10, 43));
        TimeSpan elapsed = Calendar.Elapsed(trade.IdeaMoment!.Value, now);
        Assert.That(trade.TradingAfter.GetValueOrDefault(trade.IdeaAfter!.Value) - elapsed, Is.EqualTo(new TimeSpan(2, 43, 0)));

        bool taken = trade.MoveShareEnd(trade.IdeaAfter!.Value + TimeSpan.FromHours(1), elapsed, now.AddHours(4));

        Assert.Multiple(() =>
        {
            Assert.That(taken, Is.True);
            Assert.That(trade.TradingAfter, Is.EqualTo(TimeSpan.FromHours(5)));
            Assert.That(trade.TradingDuration - elapsed, Is.EqualTo(new TimeSpan(3, 43, 0)));
            Assert.That(trade.Until, Is.EqualTo(now.AddHours(4)), "the end of the list is the estimate of the calendar");
            Assert.That(ShareTrader.Due(trade, Calendar, now.Add(new TimeSpan(2, 43, 0))), Is.False, "the end of the idea no longer closes it");
            Assert.That(ShareTrader.Due(trade, Calendar, now.Add(new TimeSpan(3, 43, 0))), Is.True);
        });
    }

    // Spec «Часы стоят при закрытой бирже»: at 18:00 30 min left and «+1 ч»; the session ends at 18:40.
    [Test]
    public void The_clock_of_the_end_stands_while_the_exchange_is_closed()
    {
        DateTimeOffset now = MoexDays.Msk(Tuesday, 18);
        // Three and a half hours of trading time since the idea at 14:30 leave 30 minutes of its four at 18:00.
        Trade trade = Opened(MoexDays.Msk(Tuesday, 14, 30));
        TimeSpan elapsed = Calendar.Elapsed(trade.IdeaMoment!.Value, now);

        Assert.That(trade.MoveShareEnd(TimeSpan.FromHours(5), elapsed, now), Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(ShareTrader.Due(trade, Calendar, MoexDays.Msk(Tuesday, 19, 30)), Is.False, "not at 19:30");
            Assert.That(ShareTrader.Due(trade, Calendar, MoexDays.Msk(Tuesday.AddDays(1), 10, 49)), Is.False);
            Assert.That(ShareTrader.Due(trade, Calendar, MoexDays.Msk(Tuesday.AddDays(1), 10, 50)), Is.True, "50 minutes of the next main session");
        });
    }

    // Spec «Плюс день»: a session of 8 h 40 min more is the same moment of the next trading day.
    [Test]
    public void A_day_more_is_one_main_session_and_ends_at_the_same_moment_of_the_next_trading_day()
    {
        DateTimeOffset now = MoexDays.Msk(Tuesday, 12);
        Trade trade = Opened(MoexDays.Msk(Tuesday, 11));
        TimeSpan elapsed = Calendar.Elapsed(trade.IdeaMoment!.Value, now);
        TimeSpan session = ShareTrader.SessionLength(Calendar, now)!.Value;

        trade.MoveShareEnd(trade.IdeaAfter!.Value + session, elapsed, now);

        Assert.That(session, Is.EqualTo(new TimeSpan(8, 40, 0)));
        Assert.That(Calendar.Add(trade.IdeaMoment!.Value, trade.TradingDuration!.Value), Is.EqualTo(MoexDays.Msk(Tuesday.AddDays(1), 15)));
    }

    // Spec «Плюс день»: the length of the session of today, or of the next trading day on a day off.
    [Test]
    public void The_length_of_a_session_is_that_of_today_or_of_the_next_trading_day()
    {
        var calendar = new TradingCalendar([MoexDays.Closed(new DateOnly(2026, 12, 5)), MoexDays.Closed(new DateOnly(2026, 12, 6)), MoexDays.Session(new DateOnly(2026, 12, 7), "10:00", "15:00", "15:05")]);

        Assert.Multiple(() =>
        {
            Assert.That(ShareTrader.SessionLength(Calendar, MoexDays.Msk(Tuesday, 21)), Is.EqualTo((TimeSpan?)new TimeSpan(8, 40, 0)));
            Assert.That(ShareTrader.SessionLength(calendar, MoexDays.Msk(2026, 12, 5, 12)), Is.EqualTo((TimeSpan?)TimeSpan.FromHours(5)));
            Assert.That(ShareTrader.SessionLength(calendar, MoexDays.Msk(2026, 12, 8, 12)), Is.Null, "a day the calendar does not know");
        });
    }

    // Spec «Вернули срок идеи»: the duration of the idea is kept as none of its own.
    [Test]
    public void The_end_of_the_idea_back_keeps_no_duration_of_its_own()
    {
        DateTimeOffset now = MoexDays.Msk(Tuesday, 12);
        Trade trade = Opened(MoexDays.Msk(Tuesday, 11));
        TimeSpan elapsed = Calendar.Elapsed(trade.IdeaMoment!.Value, now);
        trade.MoveShareEnd(TimeSpan.FromHours(8), elapsed, now.AddHours(7));

        bool taken = trade.MoveShareEnd(trade.IdeaAfter!.Value, elapsed, now.AddHours(3));

        Assert.That((taken, trade.TradingAfter, trade.TradingDuration), Is.EqualTo((true, (TimeSpan?)null, (TimeSpan?)TimeSpan.FromHours(4))));
        Assert.That(trade.Until, Is.EqualTo(now.AddHours(3)));
    }

    // Spec «Срок идеи уже прошёл»: less than a minute of trading time to the end is refused, the end stays.
    [Test]
    public void An_end_nearer_than_a_minute_of_trading_time_or_past_is_not_taken()
    {
        DateTimeOffset now = MoexDays.Msk(Tuesday, 16);
        Trade trade = Opened(MoexDays.Msk(Tuesday, 11));
        TimeSpan elapsed = Calendar.Elapsed(trade.IdeaMoment!.Value, now);
        trade.MoveShareEnd(TimeSpan.FromHours(8), elapsed, now.AddHours(3));
        DateTimeOffset until = trade.Until!.Value;

        Assert.Multiple(() =>
        {
            Assert.That(trade.MoveShareEnd(trade.IdeaAfter!.Value, elapsed, now), Is.False, "five hours passed, the idea had four");
            Assert.That(trade.MoveShareEnd(elapsed + TimeSpan.FromSeconds(59), elapsed, now), Is.False);
            Assert.That((trade.TradingAfter, trade.Until), Is.EqualTo(((TimeSpan?)TimeSpan.FromHours(8), until)));
            Assert.That(trade.MoveShareEnd(elapsed + Trade.EndMargin, elapsed, now.AddMinutes(1)), Is.True);
        });
    }

    // Spec «Срок сделки по акции не открытой»; a trade on Bybit has no end in trading time.
    [Test]
    public void Only_an_open_trade_on_a_share_moves_its_end_in_trading_time()
    {
        Trade pending = TradeGenerator.Share(created: MoexDays.Msk(Tuesday, 11));
        Trade bybit = TradeGenerator.Long();
        bybit.Apply([new TradeFill("e1", bybit.Id, TradeSide.Long, 237.40m, bybit.Quantity, 0.1m, FillKind.Entry, null, TradeGenerator.Click)]);

        Assert.Throws<InvalidOperationException>(() => pending.MoveShareEnd(TimeSpan.FromHours(5), TimeSpan.Zero, MoexDays.Msk(Tuesday, 16)));
        Assert.Throws<InvalidOperationException>(() => bybit.MoveShareEnd(TimeSpan.FromHours(5), TimeSpan.Zero, MoexDays.Msk(Tuesday, 16)));
    }

    // An open long of 3 lots by an idea of four hours at <paramref name="ideaMoment" />.
    private static Trade Opened(DateTimeOffset ideaMoment)
    {
        Trade share = TradeGenerator.Share(created: ideaMoment.AddMinutes(10), after: TimeSpan.FromHours(4));
        var trade = new Trade
        {
            Id = share.Id,
            IdeaId = share.IdeaId,
            Symbol = share.Symbol,
            Exchange = share.Exchange,
            InstrumentUid = share.InstrumentUid,
            Lot = share.Lot,
            Currency = share.Currency,
            FeeRate = share.FeeRate,
            IdeaAfter = share.IdeaAfter,
            Side = share.Side,
            StrategyId = share.StrategyId,
            Strategy = share.Strategy,
            Version = share.Version,
            Timeframe = share.Timeframe,
            IdeaMoment = ideaMoment,
            IdeaUntil = share.IdeaUntil,
            Until = share.Until,
            IdeaEntry = share.IdeaEntry,
            AccountId = share.AccountId,
            AccountName = share.AccountName,
            Amount = share.Amount,
            Leverage = share.Leverage,
            ClickPrice = share.ClickPrice,
            Quantity = share.Quantity,
            Stop = share.Stop,
            StopSource = share.StopSource,
            Target = share.Target,
            EntryWait = share.EntryWait,
            StopAttempts = share.StopAttempts,
            CreatedAt = share.CreatedAt
        };
        trade.Apply([new TradeFill("ti:o1:t1", trade.Id, TradeSide.Long, 306.70m, trade.Quantity, 4.60m, FillKind.Entry, null, share.CreatedAt)]);
        return trade;
    }
}
