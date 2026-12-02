using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Services.Candidates;
using ProfitFox.Tests.Shared.Fakes.Exchange;

namespace ProfitFox.Tests.Unit.Application.Services.Candidates;

/// <summary>
///     Review finding 4 (change use-live-book-in-candidate-pilot, design.md, decision 2): sixty needed pairs are subscribed
///     at most a few a pass, the most needed first, up to the limit of subscriptions.
/// </summary>
public sealed class CandidateLivePairsTests
{
    [Test]
    public async Task Sixty_needed_pairs_open_a_few_a_pass_the_most_needed_first_up_to_the_limit()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        var feed = new FakeLivePairs(time);
        string[] needed = [.. Enumerable.Range(0, 60).Select(index => $"P{index:00}USDT")];
        foreach (string symbol in needed)
        {
            feed.Set(symbol, 1, 1.01m);
        }

        await using var pairs = new CandidateLivePairs(feed, time);
        var limits = new CandidateLiveLimits(MaxSubscriptions: 50, MaxOpeningsPerPass: 5, MaxUnsynced: TimeSpan.FromSeconds(30), OpenTimeout: TimeSpan.FromSeconds(3));

        await pairs.KeepAsync(needed, limits, CancellationToken.None);
        Assert.That(feed.Open, Is.EqualTo(needed.Take(5)));

        List<int> counts = [];
        for (int pass = 0; pass < 12; pass++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await pairs.KeepAsync(needed, limits, CancellationToken.None);
            counts.Add(feed.Open.Count);
        }

        Assert.That(counts, Is.EqualTo(new[] { 10, 15, 20, 25, 30, 35, 40, 45, 50, 50, 50, 50 }));
        Assert.That(feed.Open, Is.EqualTo(needed.Take(50)), "the most needed fifty");

        string[] position = ["P59USDT"];
        await pairs.KeepAsync([.. position, .. needed.Take(49)], limits, CancellationToken.None);
        Assert.That(feed.Open, Does.Contain("P59USDT"), "a pair no longer needed gives its place to the first of the list");
    }
}
