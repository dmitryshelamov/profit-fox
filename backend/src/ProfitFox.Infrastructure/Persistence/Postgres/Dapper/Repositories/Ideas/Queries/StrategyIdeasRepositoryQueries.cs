namespace ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Ideas.Queries;

/// <summary>
///     The statements on <c>strategy_ideas</c>, a row per strategy and exchange that has its ideas set (change add-moex-ideas,
///     design.md, decision 1).
/// </summary>
internal static class StrategyIdeasRepositoryQueries
{
    private const string Columns = """strategy_id AS "StrategyId", enabled AS "Enabled", timeframes AS "Timeframes", exchange AS "Exchange" """;

    public const string Find = $"SELECT {Columns} FROM strategy_ideas WHERE strategy_id = @StrategyId AND exchange = @Exchange";

    public const string All = $"SELECT {Columns} FROM strategy_ideas";

    public const string Set =
        """
        INSERT INTO strategy_ideas (strategy_id, exchange, enabled, timeframes, updated_at) VALUES (@StrategyId, @Exchange, @Enabled, @Timeframes, now())
        ON CONFLICT (strategy_id, exchange) DO UPDATE SET enabled = EXCLUDED.enabled, timeframes = EXCLUDED.timeframes, updated_at = now()
        """;
}
