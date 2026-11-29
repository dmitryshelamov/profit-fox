using Microsoft.Extensions.Logging;

using ProfitFox.Application.Ports.MarketData.Feed;
using ProfitFox.Application.Services.Ideas;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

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

    // Third round, finding N5 (the leftover of the second round, finding 5). The clock of the rig stands at 13:00 of Sunday
    // 2026-11-22 in Moscow: the feed catches up 24 hours and brings no minute of a share, and the close of Friday is read from
    // history once for each share.
    private static readonly DateOnly Sunday = new DateOnly(2026, 11, 22);

    private static readonly DateOnly Friday = Sunday.AddDays(-2);

    private static readonly DateOnly Monday = Sunday.AddDays(1);

    private static readonly TradingCalendar Calendar = Calendar(Sunday.AddDays(-14), Sunday.AddDays(8));

    [Test]
    public async Task After_a_restart_on_Sunday_the_first_minute_of_Monday_changes_against_the_close_of_Friday()
    {
        var rig = new ScannerRig(calendar: Calendar);
        rig.History.Candles["sber"] = (interval, _) => interval == TimeSpan.FromDays(1) ? [Day(Friday, close: "300")] : [];
        await rig.Scanner.StartAsync(CancellationToken.None);
        await rig.Scanner.ApplyAsync(new MarketPairs(rig.Instruments) { Shares = [Sber] }, CancellationToken.None);
        await rig.Warm();
        await rig.Minutes("BTCUSDT", Ten, 1, close: 101);
        await rig.At(Ten.AddMinutes(1).AddSeconds(15));
        MarketPair sunday = rig.Market.Pairs.Single(pair => pair.Symbol == "SBER");

        rig.Time.SetUtcNow(Msk(Monday, 10, 1));
        await rig.Scanner.ApplyAsync(new LiveMinute("SBER", Msk(Monday, 10), 298, 298, 296, 297, 40, 11_880), CancellationToken.None);
        await rig.Minutes("BTCUSDT", Msk(Monday, 10), 1, close: 101);
        await rig.At(Msk(Monday, 10, 1).AddSeconds(15));

        MarketPair monday = rig.Market.Pairs.Single(pair => pair.Symbol == "SBER");
        Assert.That((monday.Price, monday.Change1h, monday.Change4h, monday.Change24h), Is.EqualTo((297m, (decimal?)(297m / 300m - 1), (decimal?)(297m / 300m - 1), (decimal?)(297m / 300m - 1))), "against the close of Friday, not empty");
        Assert.That(monday.Turnover24h, Is.EqualTo(11_880m), "the minutes of Monday");
        Assert.That((sunday.Price, sunday.Change24h, sunday.Turnover24h), Is.EqualTo((300m, (decimal?)null, (decimal?)null)), "on Sunday the last price is known, and nothing is made up for the rest");
        Assert.That(rig.History.Asked.Where(asked => asked.Contains("sber", StringComparison.Ordinal)), Is.EqualTo(new[] { "share-candles sber" }), "one read for the share");
    }

    [Test]
    public async Task A_close_the_service_still_loads_is_asked_again_after_the_retry_and_then_no_more()
    {
        var rig = new ScannerRig(calendar: Calendar);
        rig.History.Candles["sber"] = (interval, _) => interval == TimeSpan.FromDays(1) ? [Day(Friday, close: "300")] : [];
        rig.History.Loading.Add("sber");
        await rig.Scanner.StartAsync(CancellationToken.None);
        await rig.Scanner.ApplyAsync(new MarketPairs(rig.Instruments) { Shares = [Sber] }, CancellationToken.None);
        await rig.Warm();
        await rig.Warm();
        int whileLoading = Reads(rig);

        rig.History.Loading.Remove("sber");
        rig.Time.Advance(TimeSpan.FromSeconds(30));
        await rig.Warm();
        int beforeTheRetry = Reads(rig);
        rig.Time.Advance(TimeSpan.FromSeconds(31));
        await rig.Warm();
        await rig.Warm();
        rig.Time.Advance(TimeSpan.FromMinutes(5));
        await rig.Warm();

        Assert.That((whileLoading, beforeTheRetry), Is.EqualTo((1, 1)), "asked once, and not again before the retry of a warm-up");
        Assert.That(Reads(rig), Is.EqualTo(2), "asked again after the retry, and no more once it is read");
        Assert.That(rig.Scanner.Book.Snapshot("SBER")!.Price, Is.EqualTo(300m));
    }

    [Test]
    public async Task A_close_the_service_refuses_is_asked_again_and_does_not_stop_the_pairs()
    {
        var rig = new ScannerRig(calendar: Calendar);
        await rig.Enable("close-up", "8h");
        rig.History.Candles["sber"] = (interval, _) => interval == TimeSpan.FromDays(1) ? [Day(Friday, close: "300")] : [];
        rig.History.Failing["sber"] = "the service answered 503";
        await rig.Scanner.StartAsync(CancellationToken.None);
        await rig.Scanner.ApplyAsync(new MarketPairs(rig.Instruments) { Shares = [Sber] }, CancellationToken.None);
        await rig.Warm();

        Assert.That(rig.Scanner.Progress, Is.EqualTo((3, 3)), "the pairs are warm");
        Assert.That(rig.Scanner.Failures.Failed, Is.Zero, "a failed read of a share is no failed warm-up of a pair");
        Assert.That(rig.Log.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message), Has.Some.Contains("SBER"));

        rig.History.Failing.Remove("sber");
        rig.Time.Advance(TimeSpan.FromSeconds(61));
        await rig.Warm();

        Assert.That(rig.Scanner.Book.Snapshot("SBER")!.Price, Is.EqualTo(300m));
    }

    [Test]
    public async Task The_closes_of_the_shares_are_read_no_more_at_once_than_the_warm_ups()
    {
        var rig = new ScannerRig(settings: new ScannerSettings { WarmupParallelism = 2 }, calendar: Calendar);
        Instrument[] shares = [.. Enumerable.Range(1, 6).Select(index => Instrument.ShareOf($"s{index}", $"SH{index}", Sber.Share!))];
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.History.ShareHold = hold;
        await rig.Scanner.StartAsync(CancellationToken.None);
        await rig.Scanner.ApplyAsync(new MarketPairs(rig.Instruments) { Shares = shares }, CancellationToken.None);

        await rig.Scanner.TickAsync(CancellationToken.None);
        await rig.Scanner.TickAsync(CancellationToken.None);
        int atOnce = rig.History.ShareReads;
        hold.SetResult();
        await rig.Scanner.WarmupsReadAsync();
        await rig.Scanner.TickAsync(CancellationToken.None);

        Assert.That(atOnce, Is.EqualTo(2), "the limit of the warm-ups");
        Assert.That(rig.History.Asked.Count(asked => asked.StartsWith("share-candles", StringComparison.Ordinal)), Is.EqualTo(6), "one read for each share");
    }

    // The session before is within the 24 hours the feed catches up: its minutes come with the feed, and history is asked
    // only for a share the feed brought no minute of that session for.
    [Test]
    public async Task A_share_whose_session_before_the_feed_caught_up_is_not_read_and_one_it_brought_no_minute_of_is()
    {
        var rig = new ScannerRig(calendar: Calendar);
        var quiet = Instrument.ShareOf("quiet", "QUIET", Sber.Share!);
        rig.History.Candles["quiet"] = (interval, _) => interval == TimeSpan.FromDays(1) ? [Day(Monday, close: "50")] : [];
        DateOnly tuesday = Monday.AddDays(1);
        rig.Time.SetUtcNow(Msk(tuesday, 12));
        await rig.Scanner.StartAsync(CancellationToken.None);
        await rig.Scanner.ApplyAsync(new MarketPairs(rig.Instruments) { Shares = [Sber, quiet] }, CancellationToken.None);
        await rig.Warm();
        int beforeTheFeedIsLive = Reads(rig, "sber") + Reads(rig, "quiet");

        await rig.Scanner.ApplyAsync(new LiveMinute("SBER", Msk(Monday, 18, 59), 300, 300, 300, 300, 10, 3000), CancellationToken.None);
        await rig.Minutes("BTCUSDT", Msk(tuesday, 11, 59), 1, close: 101);
        await rig.At(Msk(tuesday, 12).AddSeconds(20));
        await rig.Warm();

        Assert.That(beforeTheFeedIsLive, Is.Zero, "the feed may still bring the minutes of Monday");
        Assert.That((Reads(rig, "sber"), Reads(rig, "quiet")), Is.EqualTo((0, 1)));
        Assert.That(rig.Scanner.Book.Snapshot("QUIET")!.Price, Is.EqualTo(50m));
    }

    [Test]
    public async Task A_calendar_that_does_not_answer_puts_the_closes_off_and_leaves_the_pairs_alone()
    {
        var rig = new ScannerRig(calendar: Calendar);
        await rig.Enable("close-up", "8h");
        rig.History.Candles["sber"] = (interval, _) => interval == TimeSpan.FromDays(1) ? [Day(Friday, close: "300")] : [];
        rig.Calendars!.Failing = true;
        await rig.Scanner.StartAsync(CancellationToken.None);
        await rig.Scanner.ApplyAsync(new MarketPairs(rig.Instruments) { Shares = [Sber] }, CancellationToken.None);
        await rig.Warm();
        await rig.Warm();
        int readsWhileFailing = rig.Calendars.Reads;

        rig.Calendars.Failing = false;
        rig.Time.Advance(TimeSpan.FromSeconds(61));
        await rig.Warm();

        Assert.That(rig.Scanner.Progress, Is.EqualTo((3, 3)), "the pairs are warm");
        Assert.That(readsWhileFailing, Is.EqualTo(1), "the calendar is not asked again on every pass");
        Assert.That(rig.Scanner.Book.Snapshot("SBER")!.Price, Is.EqualTo(300m));
    }

    [Test]
    public async Task Without_shares_in_the_set_the_calendar_is_not_asked()
    {
        var rig = new ScannerRig(calendar: Calendar);
        await rig.Start();

        Assert.That(rig.Calendars!.Reads, Is.Zero);
    }

    private static int Reads(ScannerRig rig, string id = "sber")
    {
        return rig.History.Asked.Count(asked => asked == $"share-candles {id}");
    }

    // The candle of a day of a share as history assembles it: from the open of the session to the end of its auction.
    private static HistoryCandle Day(DateOnly day, string close)
    {
        return new HistoryCandle(Msk(day, 10), "299", "301", "298", close, "1000", "300000", null) { CloseTime = Msk(day, 19) };
    }
}
