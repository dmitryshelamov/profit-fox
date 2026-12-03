using ProfitFox.Domain.ValueObjects.Market;

namespace ProfitFox.Domain.Repositories;

/// <summary>
///     The events of the pump (change add-pump-events, design.md, decisions 5 and 7): kept without a term, those of a pair
///     that left the set of pairs too; at most one per pair and moment.
/// </summary>
public interface IPumpEventRepository
{
    /// <summary>
    ///     Writes the events; one whose pair and moment are already there is skipped, and the one there stays as it was.
    /// </summary>
    Task AddAsync(IReadOnlyCollection<PumpEvent> events, CancellationToken cancellationToken);

    /// <summary>
    ///     The last event of each pair, whatever its age: the pause of the detector counts from it after a start.
    /// </summary>
    Task<IReadOnlyList<PumpEvent>> LatestAsync(CancellationToken cancellationToken);

    /// <summary>
    ///     The events of a pair, the latest first, at most <paramref name="limit" />.
    /// </summary>
    Task<IReadOnlyList<PumpEvent>> ListAsync(string symbol, int limit, CancellationToken cancellationToken);
}
