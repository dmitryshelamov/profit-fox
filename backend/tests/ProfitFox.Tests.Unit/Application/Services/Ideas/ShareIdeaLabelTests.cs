using ProfitFox.Application.Ports.MarketData.Feed;
using ProfitFox.Application.Services.Ideas;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.ValueObjects.Ideas;
using ProfitFox.Domain.ValueObjects.MarketData;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Unit.Application.Services.Ideas;

/// <summary>
///     Change add-moex-ideas, task 5.1: spec idea-labels «Метка на идее акции» and «Всплеск по акциям» in the scanner on
///     fakes. The main session is 09:00–18:55 of Moscow with the auction to 19:00; the windows of 1h end on the hour.
/// </summary>
public sealed class ShareIdeaLabelTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 30);
    private static readonly DateOnly Tuesday = Monday.AddDays(1);
    private static readonly TimeSpan H1 = TimeSpan.FromHours(1);
    private static readonly TimeSpan D1 = TimeSpan.FromDays(1);
    private static readonly TradingCalendar Calendar = new TradingCalendar(Weekdays(Monday.AddDays(-30), Monday.AddDays(30), start: "09:00"));

    [Test]
    public async Task A_label_of_1d_on_the_day_candle_of_yesterday_is_put_on_the_idea_of_a_share_of_today()
    {
        ScannerRig rig = Rig(Msk(Tuesday, 11, 30), pairs: []);
        await rig.Label("day-drop", "упала за сутки", D1, CloseBelow(100));
        await Enable(rig, bybit: false);
        await Start(rig, [Share("sber", "SBER")], pairs: []);

        await rig.Minutes("SBER", Msk(Tuesday, 11, 30), 30, close: 101);
        await rig.At(Msk(Tuesday, 12).AddSeconds(15));

        Idea idea = rig.Ideas.Ideas.Single();
        Assert.That((idea.Symbol, idea.Moment), Is.EqualTo(("SBER", Msk(Tuesday, 12))));
        Assert.That(idea.Labels, Is.EqualTo(new[] { "упала за сутки" }), "the day candle closed yesterday at 19:00 is below 100");
    }

    [Test]
    public async Task A_label_of_BTC_goes_to_the_ideas_of_pairs_only()
    {
        ScannerRig rig = Rig(Msk(Monday, 12, 30));
        await rig.Label("btc-drop", "↓ BTC", H1, ScannerRig.BtcBelow(100));
        await Enable(rig, bybit: true);
        await Start(rig, [Share("sber", "SBER")], pairs: null);

        await rig.Minutes("BTCUSDT", Msk(Monday, 12, 30), 30, close: 99);
        await rig.Minutes("ETHUSDT", Msk(Monday, 12, 30), 30, close: 101);
        await rig.Minutes("SBER", Msk(Monday, 12, 30), 30, close: 101);
        await rig.At(Msk(Monday, 13).AddSeconds(15));

        Assert.That(rig.Ideas.Ideas.Single(idea => idea.Symbol == "ETHUSDT").Labels, Is.EqualTo(new[] { "↓ BTC" }));
        Assert.That(rig.Ideas.Ideas.Single(idea => idea.Symbol == "SBER").Labels, Is.Empty);
    }

    [Test]
    public async Task A_label_of_the_funding_rate_is_not_computed_on_shares()
    {
        ScannerRig rig = Rig(Msk(Monday, 12, 30), pairs: []);
        await rig.Label("hot-funding", "фандинг", H1, FundingAbove(0.0005m));
        await Enable(rig, bybit: false);
        await Start(rig, [Share("sber", "SBER")], pairs: []);

        await rig.Minutes("SBER", Msk(Monday, 12, 30), 30, close: 101);
        await rig.At(Msk(Monday, 13).AddSeconds(15));

        Assert.That(rig.Ideas.Ideas.Single().Labels, Is.Empty);
        Assert.That(rig.History.ShareAsked.Count(asked => asked.Interval == H1), Is.EqualTo(1), "the strategy warms up; the label is not computed on shares");
    }

    [Test]
    public async Task Without_a_strategy_on_shares_the_labels_are_not_warmed_up_on_shares()
    {
        ScannerRig rig = Rig(Msk(Monday, 12, 30));
        await rig.Label("day-drop", "упала за сутки", D1, CloseBelow(100));
        await Enable(rig, bybit: true, shares: false);
        await Start(rig, [Share("sber", "SBER")], pairs: null);
        await rig.At(Msk(Monday, 13).AddSeconds(15));

        Assert.That(rig.History.ShareAsked.Count(asked => asked.Interval == D1 && asked.Id == "sber"), Is.AtMost(1), "only the close of the session before, no warm-up");
        Assert.That(rig.Scanner.Progress.Pairs, Is.EqualTo(3), "the shares do not count among the instruments");
    }

    [Test]
    public async Task Four_longs_of_shares_on_one_candle_of_1h_are_a_burst()
    {
        ScannerRig rig = Rig(Msk(Monday, 13, 30), pairs: []);
        await Enable(rig, bybit: false);
        Instrument[] shares = [Share("a", "AAAA"), Share("b", "BBBB"), Share("c", "CCCC"), Share("d", "DDDD")];
        await Start(rig, shares, pairs: []);

        foreach (Instrument share in shares)
        {
            await rig.Minutes(share.Symbol, Msk(Monday, 13, 30), 30, close: 101);
        }

        await rig.At(Msk(Monday, 14).AddSeconds(15));

        Assert.That(rig.Ideas.Ideas, Has.Count.EqualTo(4));
        Assert.That(rig.Ideas.Ideas.Select(idea => idea.Labels), Has.All.EqualTo(new[] { IdeasSettings.BurstLabel }));
    }

    [Test]
    public async Task Seven_pairs_and_three_shares_on_one_close_are_no_burst()
    {
        Instrument[] pairs = ScannerRig.Many(7);
        ScannerRig rig = Rig(Msk(Monday, 13, 30), pairs: pairs);
        await Enable(rig, bybit: true, side: "short");
        Instrument[] shares = [Share("a", "AAAA"), Share("b", "BBBB"), Share("c", "CCCC")];
        await Start(rig, shares, pairs: pairs);

        foreach (Instrument instrument in pairs.Concat(shares))
        {
            await rig.Minutes(instrument.Symbol, Msk(Monday, 13, 30), 30, close: 101);
        }

        await rig.At(Msk(Monday, 14).AddSeconds(15));

        Assert.That(rig.Ideas.Ideas.Count(idea => idea.Exchange == MarketExchange.Bybit), Is.EqualTo(7));
        Assert.That(rig.Ideas.Ideas.Count(idea => idea.Exchange == MarketExchange.TInvest), Is.EqualTo(3));
        Assert.That(rig.Ideas.Ideas.SelectMany(idea => idea.Labels), Is.Empty, "seven pairs are short of 8, three shares of 4");
    }

    private static ScannerRig Rig(DateTimeOffset now, Instrument[]? pairs = null)
    {
        var rig = new ScannerRig(pairs: pairs, calendar: Calendar);
        rig.Time.SetUtcNow(now);
        return rig;
    }

    // close-up on 1h on the shares, and on the pairs when asked.
    private static async Task Enable(ScannerRig rig, bool bybit, bool shares = true, string side = "long")
    {
        Guid id = await rig.Enable("close-up", "4h", side: side, timeframes: H1);
        await rig.Enabled.SetAsync(new StrategyIdeas(id, bybit, [H1]), CancellationToken.None);
        if (shares)
        {
            await rig.Enabled.SetAsync(new StrategyIdeas(id, true, [H1], MarketExchange.TInvest), CancellationToken.None);
        }
    }

    private static async Task Start(ScannerRig rig, Instrument[] shares, Instrument[]? pairs)
    {
        foreach (Instrument share in shares)
        {
            rig.History.Candles[share.Id] = (interval, before) =>
            [
                .. Calendar.Windows(TradingCalendar.MidnightOf(Calendar.FirstDay!.Value), before, interval)
                    .Select(window => new HistoryCandle(window.From, "99", "100", "98", "99", "10", Turnover: null, BuyVolume: null) { CloseTime = window.Until })
            ];
        }

        await rig.Scanner.StartAsync(CancellationToken.None);
        await rig.Scanner.ApplyAsync(new MarketPairs(pairs ?? rig.Instruments) { Shares = shares }, CancellationToken.None);
        await rig.Warm();
        await rig.Warm();
    }

    private static Instrument Share(string id, string ticker)
    {
        return Instrument.ShareOf(id, ticker, new ShareTerms($"uid-{id}", ticker, 10, 0.01m, ShortEnabled: true));
    }

    // A state: the close of the candle below the level.
    private static string CloseBelow(decimal level)
    {
        return $$"""
                 {
                   "formatVersion": 1,
                   "outputs": [{ "name": "down", "type": "boolean" }],
                   "nodes": [
                     { "id": "c", "kind": "candle" },
                     { "id": "low", "kind": "compare", "settings": { "operation": "lt" }, "inputs": { "b": {{level}} } },
                     { "id": "out", "kind": "outputs" }
                   ],
                   "wires": [{ "from": "c.close", "to": "low.a" }, { "from": "low.result", "to": "out.down" }]
                 }
                 """;
    }

    // A state: the rate of the last payment above the level.
    private static string FundingAbove(decimal level)
    {
        return $$"""
                 {
                   "formatVersion": 1,
                   "outputs": [{ "name": "hot", "type": "boolean" }],
                   "nodes": [
                     { "id": "f", "kind": "funding-rate" },
                     { "id": "high", "kind": "compare", "settings": { "operation": "gt" }, "inputs": { "b": {{ScannerRig.Text(level)}} } },
                     { "id": "out", "kind": "outputs" }
                   ],
                   "wires": [{ "from": "f.value", "to": "high.a" }, { "from": "high.result", "to": "out.hot" }]
                 }
                 """;
    }
}
