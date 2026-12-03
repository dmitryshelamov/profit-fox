using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Exceptions;

/// <summary>
///     The settings of the pump were refused with every problem, each at its field (change add-pump-events, spec pump-events
///     «Границы настроек пампа»); nothing was written.
/// </summary>
public sealed class PumpSettingsRequestException(IReadOnlyList<SettingsProblem> problems)
    : Exception(string.Join("; ", problems.Select(problem => $"{problem.Field}: {problem.Reason}")))
{
    public IReadOnlyList<SettingsProblem> Problems { get; } = problems;
}