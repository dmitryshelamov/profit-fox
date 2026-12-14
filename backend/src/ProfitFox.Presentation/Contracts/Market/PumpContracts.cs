namespace ProfitFox.Presentation.Contracts.Market;

/// <summary>
///     The last event of the pump of a pair in its row (change add-pump-events, design.md, decision 10): its moment in
///     milliseconds, its price and its rise as a fraction — <c>0.34</c> for 34 %.
/// </summary>
public sealed record PumpBadgeResponse(long Moment, double Price, double Rise);

/// <summary>
///     An event of the pump of a pair: its moment in milliseconds, its price, its rise as a fraction and the turnover of its
///     window in USDT.
/// </summary>
public sealed record PumpEventResponse(long Moment, double Price, double Rise, double Turnover);

/// <summary>
///     The settings of the pump (spec pump-events «Настройки пампа»): whether the detector raises events, the least rise in
///     percent, the window in hours, the least turnover of the window in USDT — 0 for none —, the pause between two events of
///     a pair in hours and how long an event stands in the column «Памп» in hours.
/// </summary>
public sealed record PumpSettingsResponse(bool Enabled, double RisePercent, int WindowHours, long TurnoverUsdt, int PauseHours, int ShownHours);

/// <summary>
///     The settings of the pump to save, all six at once (spec pump-events «Границы настроек пампа»): the rise from 5 to
///     1000 % with at most one digit after the point, the window from 1 to 24 hours, the turnover from 0 to a billion USDT,
///     the pause from 1 to 720 hours and the showing from 1 to 168 hours; a value out of its bounds is 422 at its field.
/// </summary>
public sealed record PumpSettingsRequest(bool Enabled, decimal RisePercent, int WindowHours, long TurnoverUsdt, int PauseHours, int ShownHours);