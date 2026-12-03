using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Commands.Market.SavePumpSettings;

/// <summary>
///     Saves the settings of the pump in place of those before (change add-pump-events, spec pump-events «Настройки пампа»,
///     «Новые настройки и события»): the scanner takes them for the next minutes, the events already raised stay as they were.
/// </summary>
public sealed record SavePumpSettingsCommand(PumpSettings Settings) : IRequest<PumpSettings>;

internal sealed class SavePumpSettingsCommandHandler(IPumpSettingsRepository settings) : IRequestHandler<SavePumpSettingsCommand, PumpSettings>
{
    /// <exception cref="PumpSettingsRequestException">A field is out of its bounds; nothing is saved.</exception>
    public async Task<PumpSettings> Handle(SavePumpSettingsCommand request, CancellationToken cancellationToken)
    {
        IReadOnlyList<SettingsProblem> problems = request.Settings.Check();
        if (problems.Count > 0)
        {
            throw new PumpSettingsRequestException(problems);
        }

        await settings.SaveAsync(request.Settings, cancellationToken);
        return request.Settings;
    }
}