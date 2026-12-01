using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Services.Trades;

using Tinkoff.InvestApi.V1;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.TInvest;

/// <summary>
///     Change take-moex-idea-trades, task 5.4 (design.md, decision 3): the last price of a share and the word of the broker on
///     its trading, kept 5 seconds per share; spec «Торги акцией остановлены».
/// </summary>
[NonParallelizable]
public sealed class TInvestMarketClientTests
{
    private static readonly DateTimeOffset Start = new DateTimeOffset(2026, 12, 1, 7, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task The_last_price_is_the_price_of_the_broker_now_and_nothing_for_a_share_it_does_not_know()
    {
        await using TInvestRig rig = await TInvestRig.Start();
        rig.Broker.SetPrice(TInvestRig.Uid, 306.7m);

        Assert.That(await rig.Shares.LastPriceAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None), Is.EqualTo(306.7m));
        Assert.That(await rig.Shares.LastPriceAsync(TInvestRig.Credentials, "uid-unknown", CancellationToken.None), Is.Null);
        Assert.That(((GetLastPricesRequest)rig.Broker.CallsOf("GetLastPrices").First().Request).InstrumentId, Is.EqualTo(new[] { TInvestRig.Uid }));
    }

    [Test]
    public async Task A_share_in_normal_trading_takes_market_orders_by_the_api()
    {
        await using TInvestRig rig = await TInvestRig.Start();

        ShareTradingStatus status = await rig.Shares.TradingStatusAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None);

        Assert.That(status, Is.EqualTo(new ShareTradingStatus(true, true, true)));
        Assert.That(status.Open);
    }

    // Spec «Торги акцией остановлены».
    [Test]
    public async Task A_share_in_a_discrete_auction_that_takes_no_market_order_is_not_open()
    {
        await using TInvestRig rig = await TInvestRig.Start();
        rig.Broker.TradingStatus(TInvestRig.Uid, SecurityTradingStatus.DiscreteAuction, true, false);

        ShareTradingStatus status = await rig.Shares.TradingStatusAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None);

        Assert.That(status, Is.EqualTo(new ShareTradingStatus(false, true, false)));
        Assert.That(status.Open, Is.False);
    }

    [TestCase(true, false, false)]
    [TestCase(false, true, false)]
    [TestCase(true, true, true)]
    public async Task A_share_is_open_only_when_the_trading_is_normal_and_the_api_and_the_market_orders_are_taken(bool api, bool market, bool open)
    {
        await using TInvestRig rig = await TInvestRig.Start();
        rig.Broker.TradingStatus(TInvestRig.Uid, SecurityTradingStatus.NormalTrading, api, market);

        ShareTradingStatus status = await rig.Shares.TradingStatusAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None);

        Assert.That(status.Open, Is.EqualTo(open));
    }

    [Test]
    public async Task Two_reads_of_the_status_within_5_seconds_are_one_call_and_the_third_after_them_is_another()
    {
        var time = new FakeTimeProvider(Start);
        await using TInvestRig rig = await TInvestRig.Start(time);

        await rig.Shares.TradingStatusAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(4));
        rig.Broker.TradingStatus(TInvestRig.Uid, SecurityTradingStatus.BreakInTrading, true, false);
        ShareTradingStatus kept = await rig.Shares.TradingStatusAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(1));
        ShareTradingStatus fresh = await rig.Shares.TradingStatusAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None);

        Assert.That(rig.Broker.CallsOf("GetTradingStatus"), Has.Count.EqualTo(2));
        Assert.That(kept.Open, Is.True, "the word kept 4 seconds is the old one");
        Assert.That(fresh.Open, Is.False, "after the 5 seconds the broker is asked again");
    }

    [Test]
    public async Task The_status_is_kept_per_share_and_a_refused_read_is_not_kept()
    {
        var time = new FakeTimeProvider(Start);
        await using TInvestRig rig = await TInvestRig.Start(time, trading: new TInvestTrading { StatusCache = TimeSpan.FromSeconds(5) });
        rig.Broker.Share("uid-gazp", "GAZP", 10, 150m);
        await rig.Shares.TradingStatusAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None);
        await rig.Shares.TradingStatusAsync(TInvestRig.Credentials, "uid-gazp", CancellationToken.None);
        rig.Broker.Refuse("GetTradingStatus", Grpc.Core.StatusCode.Unavailable, "");
        time.Advance(TimeSpan.FromSeconds(6));

        Assert.ThrowsAsync<ProfitFox.Application.Exceptions.ExchangeUnavailableException>(() => rig.Shares.TradingStatusAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None));
        Assert.ThrowsAsync<ProfitFox.Application.Exceptions.ExchangeUnavailableException>(() => rig.Shares.TradingStatusAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None));

        Assert.That(rig.Broker.CallsOf("GetTradingStatus"), Has.Count.EqualTo(4), "two shares, then two refused reads that were not kept");
    }
}
