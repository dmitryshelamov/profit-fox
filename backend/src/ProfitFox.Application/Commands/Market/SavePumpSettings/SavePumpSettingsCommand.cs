using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Commands.Market.SavePumpSettings;

/// <summary>
///     Saves the settings of the pump in place of those before (change add-pump-events, spec pump-events «Настройки пампа»,
///     «Новые настройки и события») with the moment of the save: the scanner takes them for the minutes closed after it, the
///     events already raised stay as they were.
/// </summary>
public sealed record SavePumpSettingsCommand(PumpSettings Settings) : IRequest<PumpSettings>;

internal sealed class SavePumpSettingsCommandHandler(IPumpSettingsRepository settings, TimeProvider time) : IRequestHandler<SavePumpSettingsCommand, PumpSettings>
{
    /// <exception cref="PumpSettingsRequestException">A field is out of its bounds; nothing is saved.</exception>
    public async Task<PumpSettings> Handle(SavePumpSettingsCommand request, CancellationToken cancellationToken)
    {
        IReadOnlyList<SettingsProblem> problems = request.Settings.Check();
        if (problems.Count > 0)
        {
            throw new PumpSettingsRequestException(problems);
        }

        // The moment of the save goes with the settings: the rule acts on the minutes closed after it, and the minutes of a
        // catch-up closed before it are not judged by these settings.
        PumpSettings saved = request.Settings with { SavedAt = time.GetUtcNow() };
        await settings.SaveAsync(saved, cancellationToken);
        return saved;
    }
}