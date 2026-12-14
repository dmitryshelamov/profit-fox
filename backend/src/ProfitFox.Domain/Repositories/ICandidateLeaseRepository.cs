using ProfitFox.Domain.ValueObjects.Candidates;

namespace ProfitFox.Domain.Repositories;

/// <summary>
///     The lease of the processor of the pilot (change add-idea-candidate-shadow, design.md, decision 2): one Worker of the
///     bench asks the book and moves the attempts; the row also tells whether the pilot takes new decisions and by which
///     version, for the tab «Кандидаты». Each call is one statement on the time of the database, as the lease of the scanner.
/// </summary>
public interface ICandidateLeaseRepository
{
    /// <summary>
    ///     Takes the lease for <paramref name="worker" /> or renews it with the state of the pilot; false when another Worker
    ///     holds it and it has not run out. A Worker with <paramref name="enabled" /> takes it over from a holder with the pilot
    ///     off.
    /// </summary>
    Task<bool> TakeAsync(string worker, TimeSpan duration, bool enabled, string? version, CancellationToken cancellationToken);

    Task ReleaseAsync(string worker, CancellationToken cancellationToken);

    /// <summary>
    ///     The state of the pilot as the last holder told it; disabled before anyone took the lease.
    /// </summary>
    Task<CandidatePilotState> StateAsync(CancellationToken cancellationToken);
}
