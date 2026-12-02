using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Candidates;

namespace ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.Dapper.Repositories.Candidates;

/// <summary>
///     Change add-idea-candidate-shadow, review finding 1: the lease of the pilot — a Worker with the pilot on takes it over at
///     once from one with it off, which cannot take it back while it holds; two Workers with the pilot on do not take it from
///     each other.
/// </summary>
[NonParallelizable]
public sealed class CandidateLeaseRepositoryTests
{
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(1);

    private ICandidateLeaseRepository _lease = null!;

    [SetUp]
    public async Task Empty()
    {
        await BenchDatabase.Reset();
        _lease = BenchServices.Get<ICandidateLeaseRepository>();
    }

    [Test]
    public async Task A_Worker_with_the_pilot_on_takes_the_lease_over_from_one_with_it_off()
    {
        Assert.That(await _lease.TakeAsync("off", Lease, enabled: false, null, CancellationToken.None), Is.True);
        Assert.That(await _lease.TakeAsync("on", Lease, enabled: true, "pilot-1", CancellationToken.None), Is.True);
        Assert.That(await _lease.TakeAsync("off", Lease, enabled: false, null, CancellationToken.None), Is.False, "the holder with the pilot off lost it");
        Assert.That(await _lease.TakeAsync("other", Lease, enabled: true, "pilot-1", CancellationToken.None), Is.False, "two Workers with the pilot on wait for each other");

        CandidatePilotState state = await _lease.StateAsync(CancellationToken.None);
        Assert.That((state.Worker, state.Live, state.Enabled, state.Version), Is.EqualTo(("on", true, true, "pilot-1")));
    }
}
