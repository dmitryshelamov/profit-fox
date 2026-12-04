using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Unit.Domain.Services.Trades;

/// <summary>
///     Change add-profit-protection, task 4.2: the reason of a fill that makes the position smaller (design.md, decisions 5, 6
///     and 8; spec idea-trades «Причина закрытия»).
/// </summary>
public sealed class FillKindsTests
{
    private static readonly DateTimeOffset At = TradeGenerator.Click.AddMinutes(30);

    // Spec «Сработал стоп на бирже».
    [Test]
    public void A_fill_of_the_stop_not_moved_to_the_breakeven_is_by_the_stop()
    {
        Trade trade = TradeGenerator.Long(plan: new ProfitPlan { BreakevenTrigger = 0.3m });
        Assert.That(FillKinds.Of(Fill(ExchangeStopType.StopLoss), trade, []), Is.EqualTo((FillKind.Exit, (TradeCloseReason?)TradeCloseReason.Stop)));
    }

    // Unconfirmed: the stop on the exchange may still be the first one, so the fill is «по стопу».
    [Test]
    public void A_fill_of_the_stop_while_the_move_to_the_breakeven_is_not_confirmed_is_by_the_stop()
    {
        Trade trade = TradeGenerator.Long(plan: new ProfitPlan { BreakevenTrigger = 0.3m });
        trade.BreakevenStop = 237.67m;
        Assert.That(FillKinds.Of(Fill(ExchangeStopType.StopLoss), trade, []).Reason, Is.EqualTo(TradeCloseReason.Stop));
    }

    // Spec «Стоп в безубытке».
    [Test]
    public void A_fill_of_the_stop_moved_to_the_breakeven_is_in_the_breakeven()
    {
        Trade trade = TradeGenerator.Long(plan: new ProfitPlan { BreakevenTrigger = 0.3m });
        trade.BreakevenStop = 237.67m;
        trade.BreakevenAt = At;
        Assert.That(FillKinds.Of(Fill(ExchangeStopType.StopLoss), trade, []), Is.EqualTo((FillKind.Exit, (TradeCloseReason?)TradeCloseReason.Breakeven)));
    }

    // Spec «Сработал трейлинг».
    [Test]
    public void A_fill_of_the_trailing_stop_is_by_the_trailing()
    {
        Assert.That(FillKinds.Of(Fill(ExchangeStopType.Trailing), TradeGenerator.Long(), []), Is.EqualTo((FillKind.Exit, (TradeCloseReason?)TradeCloseReason.Trailing)));
    }

    // Spec «Последний рубеж».
    [Test]
    public void A_fill_of_the_order_of_a_level_is_by_the_level()
    {
        Trade trade = TradeGenerator.Long();
        TradeOrder level = TradeGenerator.Milestone(trade, 2, 1, 239.77m, 0.2m);
        Assert.That(FillKinds.Of(Fill(ExchangeStopType.None, level.LinkId), trade, [TradeGenerator.Order(trade, 1, TradeOrderPurpose.Entry), level]), Is.EqualTo((FillKind.Exit, (TradeCloseReason?)TradeCloseReason.Milestone)));
    }

    [Test]
    public void A_fill_of_the_target_and_of_another_conditional_order_keep_their_reasons()
    {
        Trade trade = TradeGenerator.Long();
        Assert.That(FillKinds.Of(Fill(ExchangeStopType.TakeProfit), trade, []).Reason, Is.EqualTo(TradeCloseReason.Target));
        Assert.That(FillKinds.Of(Fill(ExchangeStopType.Other), trade, []).Reason, Is.EqualTo(TradeCloseReason.Exchange));
    }

    // Change apply-loss-limit-to-open-trades, task 2.3: spec trade-risk «Шорт уже в минусе больше предела».
    [Test]
    public void A_fill_of_the_close_order_of_the_limit_of_the_loss_is_by_the_limit_of_the_loss()
    {
        Trade trade = TradeGenerator.Long();
        TradeOrder close = TradeGenerator.Order(trade, 2, TradeOrderPurpose.Close, TradeCloseReason.LossLimit, TradeOrderStatus.Sent);
        Assert.Multiple(() =>
        {
            Assert.That(FillKinds.Of(Fill(ExchangeStopType.None, close.LinkId), trade, [TradeGenerator.Order(trade, 1, TradeOrderPurpose.Entry), close]), Is.EqualTo((FillKind.Exit, (TradeCloseReason?)TradeCloseReason.LossLimit)));
            Assert.That(TradeNames.Of(TradeCloseReason.LossLimit), Is.EqualTo("lossLimit"));
            Assert.That(TradeNames.Reason("lossLimit"), Is.EqualTo(TradeCloseReason.LossLimit));
        });
    }

    // Change add-to-trade, task 2.1: the fills of an add to the position are the entry (design.md, decision 1).
    [Test]
    public void A_fill_of_an_add_to_the_position_is_the_entry()
    {
        Trade trade = TradeGenerator.Long();
        TradeOrder add = TradeGenerator.Add(trade, 2, 100m, 241m, 0.4m, TradeOrderStatus.Sent);
        var fill = new ExchangeFill("a1", "SOLUSDT", add.LinkId, TradeSide.Long, 241m, 0.4m, 0.05m, ExchangeFillType.Trade, ExchangeStopType.None, At);
        Assert.That(FillKinds.Of(fill, trade, [TradeGenerator.Order(trade, 1, TradeOrderPurpose.Entry), add]), Is.EqualTo((FillKind.Entry, (TradeCloseReason?)null)));
    }

    // Change add-to-trade, task 2.1: a buy from no order of the bench still makes the position bigger.
    [Test]
    public void A_fill_of_the_side_of_the_trade_from_no_order_of_the_bench_still_makes_the_position_bigger()
    {
        Trade trade = TradeGenerator.Long();
        TradeOrder add = TradeGenerator.Add(trade, 2, 100m, 241m, 0.4m, TradeOrderStatus.Sent);
        var fill = new ExchangeFill("w1", "SOLUSDT", "web-1", TradeSide.Long, 241m, 0.4m, 0.05m, ExchangeFillType.Trade, ExchangeStopType.None, At);
        Assert.That(FillKinds.Of(fill, trade, [TradeGenerator.Order(trade, 1, TradeOrderPurpose.Entry), add]), Is.EqualTo((FillKind.Increase, (TradeCloseReason?)null)));
    }

    private static ExchangeFill Fill(ExchangeStopType stop, string? link = null)
    {
        return new ExchangeFill("x", "SOLUSDT", link, TradeSide.Short, 237.67m, 0.4m, 0.05m, ExchangeFillType.Trade, stop, At);
    }
}
