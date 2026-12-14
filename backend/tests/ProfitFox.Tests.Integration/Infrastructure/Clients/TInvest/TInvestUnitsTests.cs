using ProfitFox.Infrastructure.Clients.TInvest;

using Tinkoff.InvestApi.V1;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.TInvest;

/// <summary>
///     Change take-moex-idea-trades, task 5.5 (design.md, decision 1): each conversion between the shares of the bench and the
///     quantities of the broker, one test per source — v2 erred by multiplying the trades of the stream by the lot.
/// </summary>
public sealed class TInvestUnitsTests
{
    [Test]
    public void The_trades_of_the_stream_are_shares_already_and_are_not_multiplied_by_the_lot()
    {
        Assert.That(TInvestUnits.SharesOfStreamTrade(30), Is.EqualTo(30m));
    }

    [Test]
    public void The_stages_of_the_state_of_an_order_are_lots_and_are_multiplied_by_the_lot()
    {
        Assert.That(TInvestUnits.SharesOfStage(3, 10m), Is.EqualTo(30m));
    }

    [Test]
    public void The_lots_executed_are_lots_and_are_multiplied_by_the_lot()
    {
        Assert.That(TInvestUnits.SharesOfLotsExecuted(3, 10m), Is.EqualTo(30m));
    }

    [Test]
    public void The_shares_of_an_order_are_divided_by_the_lot()
    {
        Assert.That(TInvestUnits.LotsOfShares(30m, 10m), Is.EqualTo(3L));
    }

    [TestCase(35, 10)]
    [TestCase(30, 0)]
    public void A_quantity_that_is_not_whole_lots_or_a_lot_that_is_not_above_zero_is_refused(int shares, int lot)
    {
        Assert.Throws<ArgumentException>(() => TInvestUnits.LotsOfShares(shares, lot));
    }

    [Test]
    public void A_price_and_an_amount_are_units_and_billionths()
    {
        Assert.That(TInvestUnits.Of(new Quotation { Units = 306, Nano = 700_000_000 }), Is.EqualTo(306.7m));
        Assert.That(TInvestUnits.Of(new MoneyValue { Currency = "rub", Units = -1, Nano = -500_000_000 }), Is.EqualTo(-1.5m));
        Assert.That(TInvestUnits.Of((Quotation?)null), Is.EqualTo(0m));
        Quotation quote = TInvestUnits.Quote(298.05m);
        Assert.That((quote.Units, quote.Nano), Is.EqualTo((298L, 50_000_000)));
    }
}
