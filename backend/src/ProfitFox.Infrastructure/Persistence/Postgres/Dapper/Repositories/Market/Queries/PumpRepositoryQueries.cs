namespace ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Market.Queries;

/// <summary>
///     The statements on <c>pump_events</c> and <c>pump_settings</c> (change add-pump-events, design.md, decisions 5–7).
/// </summary>
internal static class PumpRepositoryQueries
{
    // The events given, a column of values per field; a pair and moment already there is skipped.
    public const string AddEvents =
        """
        INSERT INTO pump_events (symbol, moment, price, rise, turnover)
        SELECT * FROM unnest(@Symbol, @Moment, @Price, @Rise, @Turnover)
        ON CONFLICT (symbol, moment) DO NOTHING
        """;

    private const string EventColumns = """symbol AS "Symbol", moment AS "Moment", price AS "Price", rise AS "Rise", turnover AS "Turnover" """;

    // The last event of each pair, by the unique index of the pair and moment.
    public const string Latest = $"SELECT DISTINCT ON (symbol) {EventColumns} FROM pump_events ORDER BY symbol, moment DESC";

    public const string OfPair = $"SELECT {EventColumns} FROM pump_events WHERE symbol = @Symbol ORDER BY moment DESC LIMIT @Limit";

    public const string GetSettings =
        """
        SELECT enabled AS "Enabled", rise_percent AS "RisePercent", window_hours AS "WindowHours", turnover_usdt AS "TurnoverUsdt",
               pause_hours AS "PauseHours", shown_hours AS "ShownHours", updated_at AS "SavedAt"
        FROM pump_settings WHERE id = 1
        """;

    // The moment of the save is the one given — the clock of the API — or that of the database without one.
    public const string SaveSettings =
        """
        INSERT INTO pump_settings (id, enabled, rise_percent, window_hours, turnover_usdt, pause_hours, shown_hours, updated_at)
        VALUES (1, @Enabled, @RisePercent, @WindowHours, @TurnoverUsdt, @PauseHours, @ShownHours, COALESCE(@SavedAt::timestamptz, now()))
        ON CONFLICT (id) DO UPDATE SET
            enabled = EXCLUDED.enabled, rise_percent = EXCLUDED.rise_percent, window_hours = EXCLUDED.window_hours,
            turnover_usdt = EXCLUDED.turnover_usdt, pause_hours = EXCLUDED.pause_hours, shown_hours = EXCLUDED.shown_hours,
            updated_at = EXCLUDED.updated_at
        """;
}