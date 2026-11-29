using ProfitFox.Application.Ports.MarketData.Feed;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Tests.Unit.Application.Services.Ideas;

/// <summary>
///     Change add-moex-shares, task 8.1: the scanner keeps the shares of the feed in the snapshot of the market with their
///     terms and computes no graph on them — the ideas on shares come with change add-moex-ideas; a hole of the feed of shares
///     is no hole of the ideas.
/// </summary>
public sealed class IdeaScannerShareTests
{
    private static readonly DateTimeOffset Ten = ScannerRig.Ten;

    private static readonly Instrument Sber = Instrument.ShareOf("sber", "SBER", new ShareTerms("uid-sber", "Сбер Банк", 10, 0.01m, ShortEnabled: true));

    [Test]
    public async Task An_enabled_strategy_gives_no_idea_on_a_share_and_the_share_is_in_the_snapshot()
    {
        var rig = new ScannerRig();
        await rig.Enable("close-up", "8h");
        await rig.Scanner.StartAsync(CancellationToken.None);
        await rig.Scanner.ApplyAsync(new MarketPairs(rig.Instruments) { Shares = [Sber] }, CancellationToken.None);
        await rig.Warm();

        await rig.Minutes("BTCUSDT", Ten, 60, close: 101);
        await rig.Minutes("SBER", Ten, 60, close: 101);
        await rig.At(Ten.AddHours(1).AddSeconds(15));

        Assert.That(rig.Ideas.Ideas.Select(idea => idea.Symbol), Is.EqualTo(new[] { "BTCUSDT" }));
        Assert.That(rig.History.Asked, Has.None.Contains("sber"), "a share is not warmed up");
        Assert.That(rig.Market.Pairs.Single(pair => pair.Symbol == "SBER"), Has.Property("Kind").EqualTo(InstrumentKind.Moex).And.Property("Exchange").EqualTo(Exchange.TInvest));
        Assert.That(rig.Market.Pairs.Single(pair => pair.Symbol == "SBER").Share, Is.EqualTo(Sber.Share));
    }

    [Test]
    public async Task A_hole_of_the_feed_of_shares_leaves_the_open_ideas_alone()
    {
        var rig = new ScannerRig();
        await rig.Enable("close-up", "8h");
        await rig.Scanner.StartAsync(CancellationToken.None);
        await rig.Scanner.ApplyAsync(new MarketPairs(rig.Instruments) { Shares = [Sber] }, CancellationToken.None);
        await rig.Warm();
        await rig.Minutes("BTCUSDT", Ten, 60, close: 101);
        await rig.At(Ten.AddHours(1).AddSeconds(15));

        await rig.Scanner.ApplyAsync(new FeedGap(FeedNames.ShareMinutes, Ten, Ten.AddHours(2)), CancellationToken.None);
        await rig.At(Ten.AddHours(1).AddSeconds(30));

        Assert.That(rig.Ideas.Ideas.Single().State, Is.EqualTo(ProfitFox.Domain.Entities.Ideas.Enums.IdeaState.Open), "not excluded for no data");
    }
}
