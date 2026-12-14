using Dapper;

using Npgsql;

using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Market.Queries;

namespace ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Market;

/// <summary>
///     The settings of the pump in the one row of <c>pump_settings</c> (change add-pump-events, design.md, decision 7): no
///     row reads as <see cref="PumpSettings.Default" />, a save replaces the row.
/// </summary>
internal sealed class PumpSettingsRepository(NpgsqlDataSource database) : IPumpSettingsRepository
{
    public async Task<PumpSettings> GetAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        Row? row = await connection.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(PumpRepositoryQueries.GetSettings, cancellationToken: cancellationToken));
        return row is null
            ? PumpSettings.Default
            : new PumpSettings
            {
                Enabled = row.Enabled,
                RisePercent = row.RisePercent,
                WindowHours = row.WindowHours,
                TurnoverUsdt = row.TurnoverUsdt,
                PauseHours = row.PauseHours,
                ShownHours = row.ShownHours,
                SavedAt = row.SavedAt
            };
    }

    public async Task SaveAsync(PumpSettings settings, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            PumpRepositoryQueries.SaveSettings,
            new { settings.Enabled, settings.RisePercent, settings.WindowHours, settings.TurnoverUsdt, settings.PauseHours, settings.ShownHours, settings.SavedAt },
            cancellationToken: cancellationToken));
    }

    private sealed class Row
    {
        public bool Enabled { get; init; }

        public decimal RisePercent { get; init; }

        public int WindowHours { get; init; }

        public long TurnoverUsdt { get; init; }

        public int PauseHours { get; init; }

        public int ShownHours { get; init; }

        public DateTimeOffset SavedAt { get; init; }
    }
}