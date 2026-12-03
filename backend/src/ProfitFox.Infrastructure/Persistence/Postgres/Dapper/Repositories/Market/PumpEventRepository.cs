using Dapper;

using Npgsql;

using NpgsqlTypes;

using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Market.Queries;

namespace ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Market;

/// <summary>
///     The events of the pump in <c>pump_events</c> (change add-pump-events, design.md, decisions 5–7): written in one
///     statement a batch, idempotent by the pair and the moment.
/// </summary>
internal sealed class PumpEventRepository(NpgsqlDataSource database) : IPumpEventRepository
{
    public async Task AddAsync(IReadOnlyCollection<PumpEvent> events, CancellationToken cancellationToken)
    {
        if (events.Count == 0)
        {
            return;
        }

        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(PumpRepositoryQueries.AddEvents, connection);
        command.Parameters.Add(new NpgsqlParameter("Symbol", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = events.Select(pump => pump.Symbol).ToArray() });
        command.Parameters.Add(new NpgsqlParameter("Moment", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz) { Value = events.Select(pump => pump.Moment).ToArray() });
        command.Parameters.Add(new NpgsqlParameter("Price", NpgsqlDbType.Array | NpgsqlDbType.Numeric) { Value = events.Select(pump => pump.Price).ToArray() });
        command.Parameters.Add(new NpgsqlParameter("Rise", NpgsqlDbType.Array | NpgsqlDbType.Numeric) { Value = events.Select(pump => pump.Rise).ToArray() });
        command.Parameters.Add(new NpgsqlParameter("Turnover", NpgsqlDbType.Array | NpgsqlDbType.Numeric) { Value = events.Select(pump => pump.Turnover).ToArray() });
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PumpEvent>> LatestAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        return [.. (await connection.QueryAsync<Row>(new CommandDefinition(PumpRepositoryQueries.Latest, cancellationToken: cancellationToken))).Select(row => row.ToDomain())];
    }

    public async Task<IReadOnlyList<PumpEvent>> ListAsync(string symbol, int limit, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        return [.. (await connection.QueryAsync<Row>(new CommandDefinition(PumpRepositoryQueries.OfPair, new { Symbol = symbol, Limit = limit }, cancellationToken: cancellationToken))).Select(row => row.ToDomain())];
    }

    private sealed class Row
    {
        public string Symbol { get; init; } = "";

        public DateTimeOffset Moment { get; init; }

        public decimal Price { get; init; }

        public decimal Rise { get; init; }

        public decimal Turnover { get; init; }

        public PumpEvent ToDomain()
        {
            return new PumpEvent(Symbol, Moment, Price, Rise, Turnover);
        }
    }
}
