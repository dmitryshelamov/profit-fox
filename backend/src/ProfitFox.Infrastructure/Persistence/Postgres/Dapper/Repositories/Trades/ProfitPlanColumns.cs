using System.Text.Json;

using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Trades;

/// <summary>
///     The plan of the protection of the profit in the columns <c>breakeven_trigger</c>, <c>profit_levels</c>,
///     <c>trailing_trigger</c> and <c>trailing_distance</c> of <c>trade_settings</c> and <c>trades</c> (change
///     add-profit-protection, design.md, decision 2): the levels as a JSON list of <c>{trigger, share}</c> — empty for none —,
///     the rest as numbers. A row written before the migration has them all empty: no plan.
/// </summary>
internal static class ProfitPlanColumns
{
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

    public static string? Levels(ProfitPlan plan)
    {
        return plan.Levels.Count == 0 ? null : JsonSerializer.Serialize(plan.Levels.Select(level => new LevelJson(level.Trigger, level.Share)), Json);
    }

    public static ProfitPlan Of(decimal? breakevenTrigger, string? levels, decimal? trailingTrigger, decimal? trailingDistance)
    {
        ProfitLevel[] parsed = string.IsNullOrEmpty(levels) ? [] : [.. JsonSerializer.Deserialize<LevelJson[]>(levels, Json)!.Select(level => new ProfitLevel(level.Trigger, level.Share))];
        var plan = new ProfitPlan { BreakevenTrigger = breakevenTrigger, Levels = parsed, TrailingTrigger = trailingTrigger, TrailingDistance = trailingDistance };
        return plan.Empty ? ProfitPlan.None : plan;
    }

    private sealed record LevelJson(decimal Trigger, decimal Share);
}
