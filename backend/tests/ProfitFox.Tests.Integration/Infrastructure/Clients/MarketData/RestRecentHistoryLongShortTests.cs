using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Infrastructure.Clients.MarketData;
using ProfitFox.Tests.Integration.MarketData;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.MarketData;

/// <summary>
///     Change redesign-pair-page, task 6.1: the long/short ratio of a pair from the fake market-data service, which answers as
///     the real one — the stored points of past days by <c>LongShortRatioFeed.History</c>, those of the current UTC day by
///     the REST, a point every 5 minutes (design.md, decision 3).
/// </summary>
public sealed class RestRecentHistoryLongShortTests
{
    private static readonly DateTimeOffset Midnight = new DateTimeOffset(2026, 1, 20, 0, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task The_points_of_the_days_before_come_from_History_and_those_of_today_from_the_REST()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        var clock = new FakeTimeProvider(Midnight.AddHours(3).AddMinutes(12));
        server.Data.Time = clock;
        var history = new RestRecentHistory(server.Http, server.Channel, clock);

        RecentRead<LongShortPoint> read = await history.LongShortPoints("btc", Midnight.AddHours(-3), clock.GetUtcNow(), CancellationToken.None);

        Assert.That(read.Loading, Is.False);
        Assert.That(read.Items.Select(point => point.Time), Is.EqualTo(Enumerable.Range(-36, 75).Select(step => Midnight.AddMinutes(step * 5))), "every 5 minutes, no hole at midnight");
        Assert.That(read.Items.Select(point => (point.Long, point.Short)), Is.All.EqualTo((0.5812m, 0.4188m)));
        Assert.That(server.Data.LongShortRequests.Select(request => (request.From.ToDateTimeOffset(), request.To.ToDateTimeOffset())), Is.EqualTo(new[] { (Midnight.AddHours(-3), Midnight) }));
        Assert.That(server.Data.LongShortRequests.Single().InstrumentIds, Is.EqualTo(new[] { "btc" }));
        string query = server.Data.RestQueries.Single(item => item.Contains("/long-short-ratio", StringComparison.Ordinal));
        Assert.That(DateTimeOffset.Parse(QueryHelpers.ParseQuery(query[query.IndexOf('?')..])["from"]!, System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(Midnight));
    }

    [Test]
    public async Task A_window_of_today_is_read_from_the_REST_alone()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        var clock = new FakeTimeProvider(Midnight.AddHours(14).AddMinutes(37));
        server.Data.Time = clock;
        var history = new RestRecentHistory(server.Http, server.Channel, clock);

        RecentRead<LongShortPoint> read = await history.LongShortPoints("btc", Midnight.AddHours(10).AddMinutes(37), clock.GetUtcNow(), CancellationToken.None);

        Assert.That(read.Items.Select(point => point.Time), Is.EqualTo(Enumerable.Range(0, 48).Select(step => Midnight.AddHours(10).AddMinutes(40 + (step * 5)))));
        Assert.That(server.Data.LongShortRequests, Is.Empty);
    }

    // Spec pair-long-short «Пара без доли лонгов»: a contract the exchange tells no ratio of.
    [Test]
    public async Task A_pair_without_a_ratio_has_no_points()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        var clock = new FakeTimeProvider(Midnight.AddHours(3));
        server.Data.Time = clock;
        server.Data.NoLongShort.Add("sber-contract");
        var history = new RestRecentHistory(server.Http, server.Channel, clock);

        RecentRead<LongShortPoint> read = await history.LongShortPoints("sber-contract", Midnight.AddDays(-2), clock.GetUtcNow(), CancellationToken.None);

        Assert.That((read.Loading, read.Items.Count), Is.EqualTo((false, 0)));
    }

    // As the open interest (task 21.2 of add-ideas-and-market): History that fails twice gives that the ratio loads, without
    // a request to the REST.
    [Test]
    public async Task A_History_that_fails_twice_answers_that_the_ratio_loads_without_reading_the_REST()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        var clock = new FakeTimeProvider(Midnight.AddHours(12).AddMinutes(34));
        server.Data.Time = clock;
        server.Data.Failure = Grpc.Core.StatusCode.Unavailable;
        var history = new RestRecentHistory(server.Http, server.Channel, clock);

        RecentRead<LongShortPoint> read = await history.LongShortPoints("btc", Midnight.AddDays(-3), clock.GetUtcNow(), CancellationToken.None);

        Assert.That(server.Data.LongShortRequests, Has.Count.EqualTo(2));
        Assert.That(server.Data.RestRequests.Count(request => request.StartsWith("long-short-ratio", StringComparison.Ordinal)), Is.Zero);
        Assert.That((read.Loading, read.Items.Count), Is.EqualTo((true, 0)));
    }

    // Spec pair-long-short «Доля лонгов в ответе API»: a service that does not answer is an error of the read, the page a 502.
    [Test]
    public async Task A_service_that_does_not_answer_fails_the_read()
    {
        using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:9/") };
        var clock = new FakeTimeProvider(Midnight.AddHours(14));
        var history = new RestRecentHistory(http, channel: null, clock);

        Assert.That(
            async () => await history.LongShortPoints("btc", Midnight.AddHours(10), clock.GetUtcNow(), CancellationToken.None),
            Throws.InstanceOf<HistoryUnavailableException>());
    }
}
