using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Unit.Domain.Services.Trades;

/// <summary>
///     Change add-to-trade, tasks 2.3 and 2.6: the base of the limit of the loss, the amount with the adds and the stop after an
///     add (design.md, decisions 4, 7 and 12; spec trade-risk «Стоп после добавки», «Защитный стоп»; spec manual-trades
///     «Добавка к ручной сделке», «Стоп ручной сделки при смене предела»).
/// </summary>
public sealed partial class TradeTests
{
    private const decimal BtcTick = 0.1m;

    [Test]
    public void A_new_trade_counts_its_limit_from_the_price_of_the_click_and_has_no_adds()
    {
        Trade trade = TradeGenerator.Long();
        Assert.That((trade.LimitBase, trade.AddedAmount, trade.TotalAmount), Is.EqualTo((237.40m, 0m, 100m)));
    }

    [Test]
    public void An_add_written_grows_the_amount_of_the_trade_and_one_dropped_takes_it_back()
    {
        Trade trade = TradeGenerator.OpenBtc();
        trade.AddOrdered(105m);
        Assert.That((trade.AddedAmount, trade.TotalAmount), Is.EqualTo((105m, 205m)));
        trade.AddDropped(105m);
        Assert.That((trade.AddedAmount, trade.TotalAmount), Is.EqualTo((0m, 100m)));
    }

    [Test]
    public void Only_an_open_trade_takes_an_add()
    {
        Assert.Throws<InvalidOperationException>(() => TradeGenerator.Long().AddOrdered(100m));
        Assert.Throws<InvalidOperationException>(() => TradeGenerator.Long().Added(240m, 0.01m, 3m));
    }

    // Spec trade-risk «Добавка в плюсе подтягивает стоп».
    [Test]
    public void An_add_in_the_profit_takes_the_stop_to_the_limit_from_the_new_mean()
    {
        Trade trade = TradeGenerator.OpenBtc();
        Assert.Multiple(() =>
        {
            Assert.That(trade.Added(102500m, BtcTick, 3m), Is.True);
            Assert.That((trade.LimitBase, trade.Stop, trade.StopSource), Is.EqualTo((102500m, 99425m, StopSource.Limit)));
            Assert.That(trade.StopMoved, Is.True);
        });
    }

    // Spec trade-risk «Добавка в минусе стоп не двигает».
    [Test]
    public void An_add_in_the_loss_keeps_the_base_and_the_stop()
    {
        Trade trade = TradeGenerator.OpenBtc();
        Assert.Multiple(() =>
        {
            Assert.That(trade.Added(99250m, BtcTick, 3m), Is.False);
            Assert.That((trade.LimitBase, trade.Stop, trade.StopSource, trade.StopMoved), Is.EqualTo((100000m, 97000m, StopSource.Limit, false)));
        });
    }

    // Spec trade-risk «Стоп идеи ближе нового предела».
    [Test]
    public void A_stop_of_the_idea_nearer_than_the_new_limit_stays()
    {
        Trade trade = TradeGenerator.OpenBtc(stop: 99500m, stopSource: StopSource.Idea, ideaStop: 99500m);
        Assert.Multiple(() =>
        {
            Assert.That(trade.Added(102500m, BtcTick, 3m), Is.False);
            Assert.That((trade.LimitBase, trade.Stop, trade.StopSource, trade.StopMoved), Is.EqualTo((102500m, 99500m, StopSource.Idea, false)));
        });
    }

    // Spec trade-risk «Стоп руками».
    [Test]
    public void An_add_leaves_a_stop_set_by_hand()
    {
        Trade trade = TradeGenerator.OpenBtc();
        trade.SetHandStop(96000m, BtcTick);
        trade.StopMoved = false;
        Assert.Multiple(() =>
        {
            Assert.That(trade.Added(102500m, BtcTick, 3m), Is.False);
            Assert.That((trade.LimitBase, trade.Stop, trade.StopSource, trade.StopMoved), Is.EqualTo((102500m, 96000m, StopSource.Hand, false)));
        });
    }

    // Spec trade-risk «Предел сменили после добавки».
    [Test]
    public void A_new_limit_after_an_add_counts_the_stop_from_the_base_of_the_add()
    {
        Trade trade = TradeGenerator.OpenBtc();
        trade.Added(102500m, BtcTick, 3m);
        trade.Recount(2m, BtcTick);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((100450m, StopSource.Limit)));
    }

    // Spec trade-risk «Шорт».
    [Test]
    public void An_add_to_a_short_in_the_profit_takes_its_stop_down()
    {
        Trade trade = TradeGenerator.OpenBtc(side: TradeSide.Short);
        Assert.That(trade.Stop, Is.EqualTo(103000m));
        trade.Added(98000m, BtcTick, 3m);
        Assert.That((trade.LimitBase, trade.Stop, trade.StopSource), Is.EqualTo((98000m, 100940m, StopSource.Limit)));
    }

    // Spec trade-risk «Предел от отсчёта добавки».
    [Test]
    public void The_limit_counts_from_the_base_the_add_gave()
    {
        Trade trade = TradeGenerator.OpenBtc(clickPrice: 100m, ideaStop: 95m, quantity: 1m);
        trade.Added(102.5m, 0.01m, 3m);
        Assert.Multiple(() =>
        {
            Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((99.43m, StopSource.Limit)));
            Assert.That(trade.LimitStop(3m, 0.01m), Is.EqualTo(99.43m));
        });
    }

    // Spec manual-trades «Добавка к ручной сделке в плюсе».
    [Test]
    public void An_add_to_a_trade_by_hand_in_the_profit_takes_its_stop_to_the_limit_from_the_new_mean()
    {
        Trade trade = TradeGenerator.OpenBtc(manual: true);
        trade.Added(102500m, BtcTick, 3m);
        Assert.That((trade.Manual, trade.Stop, trade.StopSource), Is.EqualTo((true, 99425m, StopSource.Limit)));
    }

    // Spec manual-trades «Введённый стоп ближе предела после добавки».
    [Test]
    public void A_typed_stop_nearer_than_the_limit_from_the_new_mean_stays()
    {
        Trade trade = TradeGenerator.OpenBtc(manual: true, stop: 99500m, stopSource: StopSource.Idea, ideaStop: 99500m);
        trade.Added(102500m, BtcTick, 3m);
        Assert.That((trade.Stop, trade.StopSource, trade.StopMoved), Is.EqualTo((99500m, StopSource.Idea, false)));
    }

    // Spec manual-trades «Предел после добавки».
    [Test]
    public void A_new_limit_of_a_trade_by_hand_after_an_add_counts_from_the_base_of_the_add()
    {
        Trade trade = TradeGenerator.OpenBtc(manual: true, clickPrice: 100m, quantity: 1m, ideaStop: 95m);
        trade.Added(102.5m, 0.01m, 3m);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((99.43m, StopSource.Limit)));
        trade.Recount(5m, 0.01m);
        Assert.That((trade.Stop, trade.StopSource), Is.EqualTo((97.38m, StopSource.Limit)));
    }
}
