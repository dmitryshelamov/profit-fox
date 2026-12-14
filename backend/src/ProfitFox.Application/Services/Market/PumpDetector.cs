using System.Globalization;

using ProfitFox.Application.Ports.MarketData.Feed;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Services.Market;

/// <summary>
///     The detector of the pump (change add-pump-events, design.md, decisions 1, 2, 4 and 5; spec pump-events): on a closed
///     minute with trades of a crypto pair it raises an event when the close is at least the threshold above the close of the
///     minute a window earlier — or of the last minute with trades before it — and the turnover of the window ending with the
///     minute is at least the threshold of the turnover, unless the pair has an event later than a pause before the close.
///     It holds the settings in use and the moment of the last event of each pair: those of the database at the start and the
///     ones it raises since, noted when found rather than when written, so a minute told again raises nothing. Not
///     thread-safe: the reader of the scanner drives it.
/// </summary>
public sealed class PumpDetector
{
    private static readonly TimeSpan OneMinute = TimeSpan.FromMinutes(1);
    private readonly Dictionary<string, DateTimeOffset> _last = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);

    /// <summary>
    ///     The settings the next minutes are looked at with; the defaults until others are given.
    /// </summary>
    public PumpSettings Settings { get; private set; } = PumpSettings.Default;

    /// <summary>
    ///     How many times the turnover of a window was read: a test sees that it is read only after the rise passed.
    /// </summary>
    public int TurnoverReads { get; private set; }

    /// <summary>
    ///     Takes new settings for the minutes looked at from now on; the events raised and the moments kept stay.
    /// </summary>
    public void Use(PumpSettings settings)
    {
        Settings = settings;
    }

    /// <summary>
    ///     Notes events already raised — the last event of each pair from the database at the start: the pause counts from them.
    /// </summary>
    public void Remember(IEnumerable<PumpEvent> latest)
    {
        foreach (PumpEvent pump in latest)
        {
            Note(pump.Symbol, pump.Moment);
        }
    }

    /// <summary>
    ///     The event the closed minute raises, already told to <paramref name="book" />; null when it raises none. The cheap
    ///     checks go first (decision 2): the switch, the trades of the minute, the kind of the pair, the save of the settings, the pause, the window
    ///     without holes and the rise; the turnover of the window — up to 1 440 minutes — is read only once the rise passed.
    /// </summary>
    public PumpEvent? Look(MarketBook book, LiveMinute minute)
    {
        PumpSettings settings = Settings;
        if (!settings.Enabled || !minute.Closed || minute.Volume <= 0 || book.KindOf(minute.Symbol) != InstrumentKind.Crypto)
        {
            return null;
        }

        DateTimeOffset moment = minute.OpenTime + OneMinute;
        // The settings act on the minutes closed after their save: a minute told again by the catch-up is not judged by a
        // threshold lowered — or a detector switched on — after it closed.
        if (settings.SavedAt is { } saved && moment <= saved)
        {
            return null;
        }

        if (_last.TryGetValue(minute.Symbol, out DateTimeOffset last) && last > moment - TimeSpan.FromHours(settings.PauseHours))
        {
            return null;
        }

        // The minute a window ago opens at the open of this one less the window; the book holds every minute since then
        // (decision 4), and a pair younger than the window has no minute with trades there or before.
        DateTimeOffset start = minute.OpenTime - TimeSpan.FromHours(settings.WindowHours);
        if (book.CoveredFrom is not { } covered || covered > start || book.CloseBefore(minute.Symbol, start + OneMinute) is not { } before || before <= 0)
        {
            return null;
        }

        decimal rise = minute.Close / before - 1;
        if (rise < settings.RisePercent / 100)
        {
            return null;
        }

        TurnoverReads++;
        decimal turnover = book.Turnover(minute.Symbol, start + OneMinute, minute.OpenTime + OneMinute);
        if (turnover < settings.TurnoverUsdt)
        {
            return null;
        }

        Note(minute.Symbol, moment);
        return new PumpEvent(minute.Symbol, moment, minute.Close, rise, turnover);
    }

    /// <summary>
    ///     The settings as the journal tells them.
    /// </summary>
    public static string Describe(PumpSettings settings)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{(settings.Enabled ? "on" : "off")}, a rise of {settings.RisePercent} % over {settings.WindowHours} h on {settings.TurnoverUsdt} USDT, a pause of {settings.PauseHours} h, shown for {settings.ShownHours} h");
    }

    private void Note(string symbol, DateTimeOffset moment)
    {
        if (!_last.TryGetValue(symbol, out DateTimeOffset held) || held < moment)
        {
            _last[symbol] = moment;
        }
    }
}