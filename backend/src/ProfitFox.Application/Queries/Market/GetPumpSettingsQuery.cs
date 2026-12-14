using MediatR;

using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Market;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The settings of the pump (change add-pump-events, spec pump-events «Настройки пампа»); before the first save, the
///     defaults.
/// </summary>
public sealed record GetPumpSettingsQuery : IRequest<PumpSettings>;

internal sealed class GetPumpSettingsQueryHandler(IPumpSettingsRepository settings) : IRequestHandler<GetPumpSettingsQuery, PumpSettings>
{
    public Task<PumpSettings> Handle(GetPumpSettingsQuery request, CancellationToken cancellationToken)
    {
        return settings.GetAsync(cancellationToken);
    }
}