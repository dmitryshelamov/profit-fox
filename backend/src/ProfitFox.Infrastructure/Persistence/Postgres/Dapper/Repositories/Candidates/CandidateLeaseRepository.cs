using Dapper;

using Npgsql;

using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Candidates;

namespace ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Candidates;

/// <summary>
///     The lease of the processor of the pilot in the one row of <c>candidate_lease</c> (change add-idea-candidate-shadow,
///     design.md, decision 2): taken, renewed and given up by one statement each on the time of the database, with the terms
///     of the lease of the scanner; the holder writes whether the pilot takes new decisions and by which version. A Worker with
///     the pilot on takes the lease over from one with it off at once: a Worker whose settings are off never holds the
///     decisions of the pilot of another.
/// </summary>
internal sealed class CandidateLeaseRepository(NpgsqlDataSource database) : ICandidateLeaseRepository
{
    private const string Name = "candidates";

    public async Task<bool> TakeAsync(string worker, TimeSpan duration, bool enabled, string? version, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        string? holder = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            """
            INSERT INTO candidate_lease (name, worker, until, enabled, version, reported_at) VALUES (@Name, @Worker, now() + @Duration, @Enabled, @Version, now())
            ON CONFLICT (name) DO UPDATE SET worker = EXCLUDED.worker, until = EXCLUDED.until, enabled = EXCLUDED.enabled, version = EXCLUDED.version,
                                             reported_at = EXCLUDED.reported_at
            WHERE candidate_lease.worker = EXCLUDED.worker OR candidate_lease.until < now() OR (EXCLUDED.enabled AND NOT candidate_lease.enabled)
            RETURNING worker
            """,
            new { Name, Worker = worker, Duration = duration, Enabled = enabled, Version = version },
            cancellationToken: cancellationToken));
        return holder == worker;
    }

    public async Task ReleaseAsync(string worker, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE candidate_lease SET until = now() WHERE name = @Name AND worker = @Worker",
            new { Name, Worker = worker },
            cancellationToken: cancellationToken));
    }

    public async Task<CandidatePilotState> StateAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        Row? row = await connection.QuerySingleOrDefaultAsync<Row>(new CommandDefinition(
            """SELECT worker AS "Worker", until > now() AS "Live", enabled AS "Enabled", version AS "Version", reported_at AS "ReportedAt" FROM candidate_lease WHERE name = @Name""",
            new { Name },
            cancellationToken: cancellationToken));
        return row is null
            ? new CandidatePilotState(null, Live: false, Enabled: false, null, null)
            : new CandidatePilotState(row.Worker, row.Live, row.Enabled, row.Version, row.ReportedAt);
    }

    private sealed class Row
    {
        public string Worker { get; init; } = "";

        public bool Live { get; init; }

        public bool Enabled { get; init; }

        public string? Version { get; init; }

        public DateTimeOffset ReportedAt { get; init; }
    }
}
