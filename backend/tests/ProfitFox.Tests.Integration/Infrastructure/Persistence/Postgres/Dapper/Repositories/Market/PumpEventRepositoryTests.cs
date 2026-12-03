using Dapper;

using Npgsql;

using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Market;

namespace ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.Dapper.Repositories.Market;

/// <summary>
///     Change add-pump-events, task 2.2: the events of the pump in <c>pump_events</c> (spec pump-events «Хранение событий»,
///     design.md, decisions 5 and 7).
/// </summary>
[NonParallelizable]
public sealed class PumpEventRepositoryTests
{
    private static readonly DateTimeOffset Sixteen = new DateTimeOffset(2026, 12, 2, 16, 0, 0, TimeSpan.Zero);

    private IPumpEventRepository _events = null!;

    [SetUp]
    public async Task Empty()
    {
        await BenchDatabase.Reset();
        _events = BenchServices.Get<IPumpEventRepository>();
    }

    [Test]
    public async Task Two_events_are_written_and_read_back_as_they_were()
    {
        var fight = new PumpEvent("FIGHTUSDT", Sixteen, 0.00402m, 0.34m, 2_100_000m);
        var wif = new PumpEvent("WIFUSDT", Sixteen.AddMinutes(-12), 3.0412m, 0.3412345678901234m, 980_000.5m);

        await _events.AddAsync([fight, wif], CancellationToken.None);

        Assert.That(await _events.ListAsync("FIGHTUSDT", 200, CancellationToken.None), Is.EqualTo(new[] { fight }));
        Assert.That(await _events.ListAsync("WIFUSDT", 200, CancellationToken.None), Is.EqualTo(new[] { wif }));
    }

    [Test]
    public async Task An_event_written_again_with_the_same_pair_and_moment_adds_no_row()
    {
        var pump = new PumpEvent("FIGHTUSDT", Sixteen, 0.00402m, 0.34m, 2_100_000m);
        await _events.AddAsync([pump], CancellationToken.None);

        await _events.AddAsync([pump with { Price = 0.005m }, new PumpEvent("FIGHTUSDT", Sixteen.AddDays(3), 0.006m, 0.31m, 700_000m)], CancellationToken.None);

        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        Assert.That(await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM pump_events"), Is.EqualTo(2));
        Assert.That((await _events.ListAsync("FIGHTUSDT", 200, CancellationToken.None))[^1], Is.EqualTo(pump), "the first one stays");
    }

    [Test]
    public async Task An_empty_batch_writes_nothing()
    {
        await _events.AddAsync([], CancellationToken.None);

        Assert.That(await _events.LatestAsync(CancellationToken.None), Is.Empty);
    }

    [Test]
    public async Task The_latest_are_the_last_event_of_each_pair()
    {
        await _events.AddAsync(
        [
            new PumpEvent("FIGHTUSDT", Sixteen.AddDays(-3), 0.003m, 0.31m, 700_000m),
            new PumpEvent("FIGHTUSDT", Sixteen, 0.00402m, 0.34m, 2_100_000m),
            new PumpEvent("WIFUSDT", Sixteen.AddDays(-40), 3m, 0.5m, 1_000_000m)
        ], CancellationToken.None);

        IReadOnlyList<PumpEvent> latest = await _events.LatestAsync(CancellationToken.None);

        Assert.That(latest.Select(pump => (pump.Symbol, pump.Moment)).OrderBy(pump => pump.Symbol, StringComparer.Ordinal), Is.EqualTo(new[] { ("FIGHTUSDT", Sixteen), ("WIFUSDT", Sixteen.AddDays(-40)) }));
    }

    [Test]
    public async Task The_events_of_a_pair_are_the_latest_first_up_to_the_limit()
    {
        await _events.AddAsync([.. Enumerable.Range(0, 5).Select(day => new PumpEvent("FIGHTUSDT", Sixteen.AddDays(-3 * day), 0.003m, 0.3m, 600_000m))], CancellationToken.None);
        await _events.AddAsync([new PumpEvent("WIFUSDT", Sixteen.AddDays(1), 3m, 0.3m, 600_000m)], CancellationToken.None);

        IReadOnlyList<PumpEvent> events = await _events.ListAsync("FIGHTUSDT", 3, CancellationToken.None);

        Assert.That(events.Select(pump => pump.Moment), Is.EqualTo(new[] { Sixteen, Sixteen.AddDays(-3), Sixteen.AddDays(-6) }));
        Assert.That(await _events.ListAsync("BTCUSDT", 200, CancellationToken.None), Is.Empty);
    }

    // Spec «Старое событие».
    [Test]
    public async Task An_event_of_a_month_ago_is_among_the_events_of_the_pair()
    {
        await _events.AddAsync([new PumpEvent("FIGHTUSDT", Sixteen.AddDays(-30), 0.003m, 0.34m, 700_000m)], CancellationToken.None);

        Assert.That((await _events.ListAsync("FIGHTUSDT", 200, CancellationToken.None)).Select(pump => pump.Moment), Is.EqualTo(new[] { Sixteen.AddDays(-30) }));
    }

    // Spec «Пара ушла из набора».
    [Test]
    public async Task The_event_of_a_pair_that_left_the_set_stays()
    {
        IMarketPairRepository pairs = BenchServices.Get<IMarketPairRepository>();
        await pairs.ReplaceAsync([new MarketPair("FIGHTUSDT", 0.004m, null, null, null, null, null, null, null, null, Sixteen)], CancellationToken.None);
        await _events.AddAsync([new PumpEvent("FIGHTUSDT", Sixteen, 0.00402m, 0.34m, 2_100_000m)], CancellationToken.None);

        await pairs.ReplaceAsync([new MarketPair("BTCUSDT", 97_000m, null, null, null, null, null, null, null, null, Sixteen)], CancellationToken.None);

        Assert.That(await _events.ListAsync("FIGHTUSDT", 200, CancellationToken.None), Has.Count.EqualTo(1));
    }
}
