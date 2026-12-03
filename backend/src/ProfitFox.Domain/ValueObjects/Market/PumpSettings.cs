using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Domain.ValueObjects.Market;

/// <summary>
///     The settings of the rule of the pump (change add-pump-events, design.md, decision 7; spec pump-events «Настройки
///     пампа»), in the units the owner sees: percent and hours, so the form, the API and the database round alike. The
///     detector turns them into fractions and spans. Before the first save the bench has <see cref="Default" />.
/// </summary>
public sealed record PumpSettings
{
    public const decimal MinRisePercent = 5m;
    public const decimal MaxRisePercent = 1000m;
    public const int MinWindowHours = 1;
    public const int MaxWindowHours = 24;
    public const long MaxTurnoverUsdt = 1_000_000_000L;
    public const int MinPauseHours = 1;
    public const int MaxPauseHours = 720;
    public const int MinShownHours = 1;
    public const int MaxShownHours = 168;

    /// <summary>
    ///     The settings of a fresh bench: on, 30 %, 6 hours, 600 000 USDT, 72 hours and 24 hours — the rule of the research
    ///     without the acceleration of the turnover.
    /// </summary>
    public static readonly PumpSettings Default = new PumpSettings();

    /// <summary>
    ///     Whether the detector raises new events; the events already raised stay and are shown while it is off.
    /// </summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    ///     The least rise of the close over the window, in percent: from 5 to 1000 with at most one digit after the point.
    /// </summary>
    public decimal RisePercent { get; init; } = 30m;

    /// <summary>
    ///     The window the rise and the turnover are counted over, in whole hours from 1 to 24.
    /// </summary>
    public int WindowHours { get; init; } = 6;

    /// <summary>
    ///     The least turnover of the pair over the window, in whole USDT from 0 to a billion; 0 — no condition of the turnover.
    /// </summary>
    public long TurnoverUsdt { get; init; } = 600_000L;

    /// <summary>
    ///     The least time between two events of a pair, in whole hours from 1 to 720.
    /// </summary>
    public int PauseHours { get; init; } = 72;

    /// <summary>
    ///     How long an event stands in the column «Памп» of «Рынок», in whole hours from 1 to 168.
    /// </summary>
    public int ShownHours { get; init; } = 24;

    /// <summary>
    ///     When these settings were saved; null for the defaults of a bench that saved none. The rule acts on the minutes
    ///     closed after this moment (spec «Новые настройки и события»): a minute the feed tells again — the catch-up of a day
    ///     after a restart — is not looked at by settings saved after it closed.
    /// </summary>
    public DateTimeOffset? SavedAt { get; init; }

    /// <summary>
    ///     Every field out of its bounds, each at the field of the request in the order of the form (spec «Границы настроек
    ///     пампа»); empty when the settings can be saved.
    /// </summary>
    public IReadOnlyList<SettingsProblem> Check()
    {
        var problems = new List<SettingsProblem>();
        if (RisePercent is < MinRisePercent or > MaxRisePercent || decimal.Round(RisePercent, 1) != RisePercent)
        {
            problems.Add(new SettingsProblem("risePercent", "Range", "от 5 до 1000 %, не больше одного знака после точки"));
        }

        if (WindowHours is < MinWindowHours or > MaxWindowHours)
        {
            problems.Add(new SettingsProblem("windowHours", "Range", "целое от 1 до 24 часов"));
        }

        if (TurnoverUsdt is < 0 or > MaxTurnoverUsdt)
        {
            problems.Add(new SettingsProblem("turnoverUsdt", "Range", "целое от 0 до 1 000 000 000 USDT"));
        }

        if (PauseHours is < MinPauseHours or > MaxPauseHours)
        {
            problems.Add(new SettingsProblem("pauseHours", "Range", "целое от 1 до 720 часов"));
        }

        if (ShownHours is < MinShownHours or > MaxShownHours)
        {
            problems.Add(new SettingsProblem("shownHours", "Range", "целое от 1 до 168 часов"));
        }

        return problems;
    }
}