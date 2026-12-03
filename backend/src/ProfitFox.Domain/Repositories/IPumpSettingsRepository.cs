using ProfitFox.Domain.ValueObjects.Market;

namespace ProfitFox.Domain.Repositories;

/// <summary>
///     The settings of the pump (change add-pump-events, design.md, decision 7): one row; before the first save,
///     <see cref="PumpSettings.Default" />.
/// </summary>
public interface IPumpSettingsRepository
{
    Task<PumpSettings> GetAsync(CancellationToken cancellationToken);

    /// <summary>
    ///     Keeps the settings in place of those before.
    /// </summary>
    Task SaveAsync(PumpSettings settings, CancellationToken cancellationToken);
}
