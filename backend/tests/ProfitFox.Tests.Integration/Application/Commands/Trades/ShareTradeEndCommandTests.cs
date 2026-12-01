using Dapper;

using Npgsql;

using ProfitFox.Application.Commands.Trades.MoveTradeEnd;
using ProfitFox.Application.Contracts.Trades;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Queries.Trades;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.Dapper.Repositories.Trades;
using ProfitFox.Tests.Shared.Calendars;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Integration.Application.Commands.Trades;

/// <summary>
///     Change edit-share-trade-stop-and-end, task 4.3 (design.md, decision 4; spec idea-trades «Срок сделки по акции
///     продлевается»): «Сохранить срок» of a trade on a share takes its duration in trading time from the moment of the idea,
///     writes the estimate of the calendar as its end, and leaves the stop orders at the broker; the form of the other exchange
///     is refused. The calendar of the bench: weekdays 10:00–18:55.
/// </summary>
[NonParallelizable]
public sealed class ShareTradeEndCommandTests
{
    private ShareCommandBench _bench = null!;

    [SetUp]
    public async Task Start()
    {
        _bench = await ShareCommandBench.Start();
    }

    [TearDown]
    public async Task Stop()
    {
        await _bench.DisposeAsync();
    }

    // Spec «Плюс час торгового времени»: the idea of four hours at 11:50, an hour more at 12:00.
    [Test]
    public async Task An_hour_more_of_trading_time_moves_the_end_and_nothing_goes_to_the_broker()
    {
        Trade trade = await _bench.Open();

        Trade moved = await _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, null, TimeSpan.FromHours(5)));

        TradeWindowInternal window = await _bench.Sender.Send(new GetTradeQuery(trade.Id));
        Assert.Multiple(() =>
        {
            Assert.That((moved.TradingAfter, moved.TradingDuration, moved.IdeaAfter), Is.EqualTo(((TimeSpan?)TimeSpan.FromHours(5), (TimeSpan?)TimeSpan.FromHours(5), (TimeSpan?)TimeSpan.FromHours(4))));
            Assert.That(moved.Until, Is.EqualTo(MoexDays.Msk(2026, 12, 1, 16, 50)));
            Assert.That(window.Item.TradingLeft, Is.EqualTo((TimeSpan?)new TimeSpan(4, 50, 0)));
            Assert.That((moved.Stop, moved.StopMoved), Is.EqualTo((67.70m, false)));
            Assert.That(_bench.Broker.Calls, Is.Empty, "the stop orders at the broker stay");
        });
    }

    // Spec «Срок продлевают вечером»: at 21:00 7 h 05 min of the 8 h of the idea traded; an hour more leaves 1 h 55 min, which
    // starts to run at the open.
    [Test]
    public async Task In_the_evening_an_hour_more_is_taken_and_runs_from_the_open_of_the_main_session()
    {
        Trade trade = await _bench.Open(after: TimeSpan.FromHours(8));
        _bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 1, 21));

        Trade moved = await _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, null, TimeSpan.FromHours(9)));
        TradeWindowInternal evening = await _bench.Sender.Send(new GetTradeQuery(trade.Id));
        _bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 2, 10, 30));
        TradeWindowInternal morning = await _bench.Sender.Send(new GetTradeQuery(trade.Id));

        Assert.Multiple(() =>
        {
            Assert.That(moved.TradingAfter, Is.EqualTo((TimeSpan?)TimeSpan.FromHours(9)));
            Assert.That(moved.Until, Is.EqualTo(MoexDays.Msk(2026, 12, 2, 11, 55)));
            Assert.That(evening.Item.TradingLeft, Is.EqualTo((TimeSpan?)new TimeSpan(1, 55, 0)));
            Assert.That(morning.Item.TradingLeft, Is.EqualTo((TimeSpan?)new TimeSpan(1, 25, 0)));
            Assert.That(evening.Item.Session, Is.EqualTo((TimeSpan?)new TimeSpan(8, 55, 0)));
        });
    }

    // Spec «Вернули срок идеи».
    [Test]
    public async Task The_end_of_the_idea_back_keeps_no_duration_of_its_own()
    {
        Trade trade = await _bench.Open();
        await _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, null, TimeSpan.FromHours(8)));

        Trade back = await _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, null, TimeSpan.FromHours(4)));

        Assert.That((back.TradingAfter, back.TradingDuration, back.Until), Is.EqualTo(((TimeSpan?)null, (TimeSpan?)TimeSpan.FromHours(4), MoexDays.Msk(2026, 12, 1, 15, 50))));
    }

    // Spec «Срок идеи уже прошёл»: at 21:00 7 h 05 min traded, the idea had four.
    [Test]
    public async Task The_end_of_the_idea_already_past_is_refused_and_the_end_stays()
    {
        Trade trade = await _bench.Open();
        _bench.Time.SetUtcNow(MoexDays.Msk(2026, 12, 1, 21));
        Trade moved = await _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, null, TimeSpan.FromHours(9)));

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, null, TimeSpan.FromHours(4))));

        Trade read = await _bench.Read(trade.Id);
        Assert.That(refused!.Message, Is.EqualTo("До срока меньше минуты торгового времени: закройте сделку кнопкой „Закрыть по рынку“."));
        Assert.That((read.TradingAfter, read.Until), Is.EqualTo(((TimeSpan?)TimeSpan.FromHours(9), moved.Until)));
    }

    // Spec «Срок сделки по акции не открытой».
    [TestCase("pending", "Срок меняется только у открытой сделки: эта ещё ждёт входа.")]
    [TestCase("closing", "Сделка уже закрывается.")]
    [TestCase("closed", "Сделка уже закрыта.")]
    public async Task A_trade_on_a_share_not_open_refuses_a_new_end(string state, string reason)
    {
        Trade trade = await _bench.Open(state);

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, null, TimeSpan.FromHours(5))));

        Trade read = await _bench.Read(trade.Id);
        Assert.That(refused!.Message, Is.EqualTo(reason));
        Assert.That((read.TradingAfter, read.Until), Is.EqualTo(((TimeSpan?)null, trade.Until)));
    }

    // Review of change edit-share-trade-stop-and-end, round 1: a trade on a share without the duration of its idea in trading
    // time — written before it was kept — has no trading time to move; the end is refused before the trade is touched.
    [Test]
    public async Task A_trade_on_a_share_without_the_duration_of_its_idea_refuses_a_new_end()
    {
        Trade trade = await _bench.Open();
        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync("UPDATE trades SET idea_after_seconds = NULL WHERE id = @Id", new { trade.Id });
        }

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => _bench.Sender.Send(new MoveTradeEndCommand(trade.Id, null, TimeSpan.FromHours(5))));

        Trade read = await _bench.Read(trade.Id);
        Assert.That(refused!.Message, Is.EqualTo("У сделки нет срока идеи в торговом времени: срок не меняется."));
        Assert.That((read.State, read.IdeaAfter, read.TradingAfter, read.Until), Is.EqualTo((TradeState.Open, (TimeSpan?)null, (TimeSpan?)null, trade.Until)));
    }

    // Design.md, decision 4: the end of a share is trading time, that of Bybit a moment; the other form is refused.
    [Test]
    public async Task The_form_of_the_other_exchange_is_refused()
    {
        Trade share = await _bench.Open();
        ExchangeAccount account = await TradeStore.Account();
        Trade bybit = (await TradeStore.Open(TradeGenerator.Long(account.Id, created: _bench.Time.GetUtcNow())))!;

        TradeRequestException? moment = Assert.ThrowsAsync<TradeRequestException>(() => _bench.Sender.Send(new MoveTradeEndCommand(share.Id, _bench.Time.GetUtcNow().AddHours(5))));
        TradeRequestException? both = Assert.ThrowsAsync<TradeRequestException>(() => _bench.Sender.Send(new MoveTradeEndCommand(share.Id, _bench.Time.GetUtcNow().AddHours(5), TimeSpan.FromHours(5))));
        TradeRequestException? trading = Assert.ThrowsAsync<TradeRequestException>(() => _bench.Sender.Send(new MoveTradeEndCommand(bybit.Id, null, TimeSpan.FromHours(5))));

        Assert.That((moment!.Message, both!.Message), Is.EqualTo(("Срок сделки по акции — торговое время: tradingAfter в минутах.", "Срок сделки по акции — торговое время: tradingAfter в минутах.")));
        Assert.That(trading!.Message, Is.EqualTo("Срок сделки Bybit — момент: until в миллисекундах."));
        Assert.That((await _bench.Read(share.Id)).Until, Is.EqualTo(share.Until));
    }
}
