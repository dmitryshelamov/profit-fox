using Microsoft.AspNetCore.WebUtilities;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Infrastructure.Clients.MarketData;
using ProfitFox.Tests.Integration.MarketData;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.MarketData;

/// <summary>
///     Change redesign-pair-page, task 5.2: the liquidations of a pair from the fake market-data service, which answers as the
///     real one does since its change add-interval-reads (task 5.1) — the stored minutes of a window read on from
///     <c>continueFrom</c>, the sums of an interval with <c>isValid</c>, a refusal.
/// </summary>
public sealed class RestRecentHistoryLiquidationTests
{
    private static readonly DateTimeOffset Hour = new DateTimeOffset(2026, 12, 8, 14, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task The_minutes_of_a_window_are_read_on_from_continueFrom()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Liquidations["sol"] = [.. Enumerable.Range(0, 1500).Select(minute => new FakeLiquidation(Hour.AddMinutes(minute), 1000m + minute, 10m))];
        IRecentHistory history = new RestRecentHistory(server.Http, server.Channel);

        RecentRead<LiquidationSum> read = await history.LiquidationMinutes("sol", Hour, Hour.AddMinutes(1500), CancellationToken.None);

        Assert.That(read.Loading, Is.False);
        Assert.That(read.Items.Select(minute => minute.Time), Is.EqualTo(Enumerable.Range(0, 1500).Select(minute => Hour.AddMinutes(minute))));
        Assert.That(read.Items[1499].Longs, Is.EqualTo(new LiquidationSide(24.99m, 2499m, 1)));
        Assert.That(read.Items[1499].Shorts, Is.EqualTo(new LiquidationSide(0.1m, 10m, 1)));
        List<string> queries = [.. server.Data.RestQueries.Where(query => query.Contains("/liquidations", StringComparison.Ordinal))];
        Assert.That(queries, Has.Count.EqualTo(2));
        Assert.That(queries, Has.None.Contains("interval"), "minutes are asked without an interval");
        Assert.That(From(queries[1]), Is.EqualTo(Hour.AddMinutes(1000)), "the second page starts where the first said to read on");
    }

    // Spec pair-liquidations «Источник ликвидаций»: the service keeps only minutes with a record.
    [Test]
    public async Task A_window_without_liquidations_has_no_minutes()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Liquidations["sol"] = [new FakeLiquidation(Hour.AddMinutes(-5), 100m, 0m)];
        IRecentHistory history = new RestRecentHistory(server.Http, server.Channel);

        RecentRead<LiquidationSum> read = await history.LiquidationMinutes("sol", Hour, Hour.AddHours(1), CancellationToken.None);

        Assert.That((read.Loading, read.Items.Count), Is.EqualTo((false, 0)));
    }

    // Spec pair-liquidations «Ликвидации по свечам», scenario «Час с ликвидациями».
    [Test]
    public async Task The_sums_of_an_interval_come_with_the_interval_in_the_request()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Liquidations["sol"] =
        [
            new FakeLiquidation(Hour, 700_000m, 10_000m, LongCount: 12, ShortCount: 1),
            new FakeLiquidation(Hour.AddMinutes(59), 500_000m, 300_000m, LongCount: 8, ShortCount: 4),
            new FakeLiquidation(Hour.AddHours(2).AddMinutes(3), 0m, 5_000m, LongCount: 0, ShortCount: 1)
        ];
        IRecentHistory history = new RestRecentHistory(server.Http, server.Channel);

        RecentRead<LiquidationSum> read = await history.LiquidationSums("sol", TimeSpan.FromHours(1), Hour, Hour.AddHours(3), CancellationToken.None);

        Assert.That(read.Items, Is.EqualTo(new[]
        {
            new LiquidationSum(Hour, new LiquidationSide(12_000m, 1_200_000m, 20), new LiquidationSide(3_100m, 310_000m, 5), Valid: true),
            new LiquidationSum(Hour.AddHours(2), LiquidationSide.None, new LiquidationSide(50m, 5_000m, 1), Valid: true)
        }), "an hour without liquidations has no row");
        string query = server.Data.RestQueries.Single(item => item.Contains("/liquidations", StringComparison.Ordinal));
        Assert.That(QueryHelpers.ParseQuery(query[query.IndexOf('?')..])["interval"].ToString(), Is.EqualTo("1h"));
    }

    [Test]
    public async Task The_sums_of_more_than_a_thousand_intervals_are_read_on_from_continueFrom()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        DateTimeOffset from = Hour.AddDays(-4);
        server.Data.Liquidations["sol"] = [.. Enumerable.Range(0, 1200).Select(step => new FakeLiquidation(from.AddMinutes(step * 5), 50m, 0m, ShortCount: 0))];
        IRecentHistory history = new RestRecentHistory(server.Http, server.Channel);

        RecentRead<LiquidationSum> read = await history.LiquidationSums("sol", TimeSpan.FromMinutes(5), from, from.AddMinutes(6000), CancellationToken.None);

        Assert.That(read.Items.Select(row => row.Time), Is.EqualTo(Enumerable.Range(0, 1200).Select(step => from.AddMinutes(step * 5))));
        Assert.That(server.Data.RestQueries.Count(query => query.Contains("/liquidations", StringComparison.Ordinal)), Is.EqualTo(2));
    }

    // Spec pair-liquidations «Неполные минуты».
    [Test]
    public async Task A_minute_heard_not_wholly_is_not_valid_and_neither_is_its_interval()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Liquidations["sol"] =
        [
            new FakeLiquidation(Hour.AddMinutes(6), 0m, 0m, LongCount: 0, ShortCount: 0, Valid: false),
            new FakeLiquidation(Hour.AddMinutes(8), 6m, 0m, ShortCount: 0),
            new FakeLiquidation(Hour.AddHours(1).AddMinutes(8), 9m, 0m, ShortCount: 0)
        ];
        IRecentHistory history = new RestRecentHistory(server.Http, server.Channel);

        RecentRead<LiquidationSum> minutes = await history.LiquidationMinutes("sol", Hour, Hour.AddHours(2), CancellationToken.None);
        RecentRead<LiquidationSum> hours = await history.LiquidationSums("sol", TimeSpan.FromHours(1), Hour, Hour.AddHours(2), CancellationToken.None);

        Assert.That(minutes.Items.Select(minute => (minute.Time, minute.Valid)), Is.EqualTo(new[] { (Hour.AddMinutes(6), false), (Hour.AddMinutes(8), true), (Hour.AddHours(1).AddMinutes(8), true) }));
        Assert.That(hours.Items.Select(hour => (hour.Time, hour.Longs.Turnover, hour.Valid)), Is.EqualTo(new[] { (Hour, 6m, false), (Hour.AddHours(1), 9m, true) }));
    }

    [Test]
    public async Task A_pair_the_service_still_loads_is_told_as_loading()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Loading.Add("sol");
        IRecentHistory history = new RestRecentHistory(server.Http, server.Channel);

        RecentRead<LiquidationSum> read = await history.LiquidationSums("sol", TimeSpan.FromHours(1), Hour, Hour.AddHours(2), CancellationToken.None);

        Assert.That(read.Loading, Is.True);
    }

    [Test]
    public async Task A_refusal_of_the_service_is_that_the_history_is_unavailable()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.LiquidationsFailure = true;
        IRecentHistory history = new RestRecentHistory(server.Http, server.Channel);

        Assert.ThrowsAsync<HistoryUnavailableException>(() => history.LiquidationMinutes("sol", Hour, Hour.AddHours(1), CancellationToken.None));
        Assert.ThrowsAsync<HistoryUnavailableException>(() => history.LiquidationSums("sol", TimeSpan.FromHours(1), Hour, Hour.AddHours(1), CancellationToken.None));
    }

    // The page of a pair gives its steps (task 23.2 of add-ideas-and-market): the read runs as one of them.
    [Test]
    public async Task With_steps_the_read_runs_as_a_step_of_the_page()
    {
        await using MarketDataServer server = await MarketDataServer.Start();
        server.Data.Liquidations["sol"] = [new FakeLiquidation(Hour.AddMinutes(1), 5m, 0m)];
        IRecentHistory history = new RestRecentHistory(server.Http, server.Channel);
        var steps = new CountedSteps();

        await history.LiquidationMinutes("sol", Hour, Hour.AddHours(1), CancellationToken.None, steps);
        await history.LiquidationSums("sol", TimeSpan.FromHours(1), Hour, Hour.AddHours(1), CancellationToken.None, steps);

        Assert.That(steps.Names, Is.EqualTo(new[] { "liquidations", "liquidations" }));
    }

    private static DateTimeOffset From(string query)
    {
        return DateTimeOffset.Parse(QueryHelpers.ParseQuery(query[query.IndexOf('?')..])["from"]!, System.Globalization.CultureInfo.InvariantCulture);
    }

    private sealed class CountedSteps : IReadSteps
    {
        public List<string> Names { get; } = [];

        public Task<T> Run<T>(string step, Func<CancellationToken, Task<T>> read, CancellationToken cancellation)
        {
            Names.Add(step);
            return read(cancellation);
        }
    }
}
