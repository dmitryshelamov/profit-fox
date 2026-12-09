using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Infrastructure.Clients.MarketData;
using ProfitFox.Tests.Integration.MarketData;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.MarketData;

/// <summary>
///     Change redesign-pair-page, task 7.2: the rate of the next funding payment by interval from the fake market-data
///     service, which answers as the real one does since its change add-interval-reads (task 7.1), and the open interest of
///     the pages of the chart as candles.
/// </summary>
public sealed class RestRecentHistoryFundingRateTests
{
    private static readonly DateTimeOffset Midnight = new DateTimeOffset(2026, 1, 20, 0, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task The_rate_by_interval_is_the_last_point_of_each_interval_at_its_open()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        var clock = new FakeTimeProvider(Midnight.AddDays(1).AddMinutes(12));
        server.Data.Time = clock;
        IRecentHistory history = new RestRecentHistory(server.Http, server.Channel, clock);

        RecentRead<FundingRatePoint> read = await history.FundingRates("sol", TimeSpan.FromHours(1), Midnight, Midnight.AddDays(1), CancellationToken.None);

        Assert.That(read.Items.Select(point => point.Time), Is.EqualTo(Enumerable.Range(0, 24).Select(hour => Midnight.AddHours(hour))));
        Assert.That(read.Items.Select(point => point.Rate), Is.All.EqualTo(0.0001m));
        string query = server.Data.RestQueries.Single(item => item.Contains("/funding-rate", StringComparison.Ordinal));
        Assert.That(QueryHelpers.ParseQuery(query[query.IndexOf('?')..])["interval"].ToString(), Is.EqualTo("1h"));
    }

    [Test]
    public async Task More_than_a_thousand_intervals_are_read_on_from_continueFrom()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        var clock = new FakeTimeProvider(Midnight.AddDays(5));
        server.Data.Time = clock;
        IRecentHistory history = new RestRecentHistory(server.Http, server.Channel, clock);

        RecentRead<FundingRatePoint> read = await history.FundingRates("sol", TimeSpan.FromMinutes(5), Midnight, Midnight.AddDays(5), CancellationToken.None);

        Assert.That(read.Items, Has.Count.EqualTo(5 * 288));
        Assert.That(server.Data.RestQueries.Count(item => item.Contains("/funding-rate", StringComparison.Ordinal)), Is.EqualTo(2));
    }

    [Test]
    public async Task A_refusal_of_the_service_is_that_the_history_is_unavailable()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.FundingRateFailure = true;
        IRecentHistory history = new RestRecentHistory(server.Http, server.Channel);

        Assert.ThrowsAsync<HistoryUnavailableException>(() => history.FundingRates("sol", TimeSpan.FromHours(1), Midnight, Midnight.AddDays(1), CancellationToken.None));
    }

    // Spec pair-indicators «OI свечами»: the candles of the page, the first one opened by the last point before it.
    [Test]
    public async Task The_open_interest_of_a_page_comes_as_candles_one_a_candle_of_the_page()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        var clock = new FakeTimeProvider(Midnight.AddHours(14).AddMinutes(12));
        server.Data.Time = clock;
        IRecentHistory history = new RestRecentHistory(server.Http, server.Channel, clock);

        RecentRead<OpenInterestCandle> read = await history.OpenInterestCandles("sol", TimeSpan.FromHours(1), clock.GetUtcNow(), 24, CancellationToken.None);

        Assert.That(read.Items.Select(candle => candle.Time), Is.EqualTo(Enumerable.Range(0, 24).Select(hour => Midnight.AddHours(-10 + hour))));
        Assert.That(read.Items, Is.All.Matches<OpenInterestCandle>(candle => candle is { Open: 24_000m, High: 24_000m, Low: 24_000m, Close: 24_000m }));
        Assert.That(server.Data.InterestRequests.Select(request => request.From.ToDateTimeOffset()), Is.EqualTo(new[] { Midnight.AddHours(-11) }), "an interval before the page, for the open of its first candle");
    }
}
