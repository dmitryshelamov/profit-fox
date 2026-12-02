using Dapper;

using Npgsql;

using ProfitFox.Domain.Entities.Candidates;
using ProfitFox.Domain.Entities.Candidates.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Lists;
using ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Candidates.Contracts;
using ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Candidates.Converters;
using ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Candidates.Queries;

namespace ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Candidates;

/// <summary>
///     The journal of the shadow selection in <c>candidate_*</c> (change add-idea-candidate-shadow, design.md, decisions 1–5).
///     A decision is written with its group under the lock of the row of the group, the place of the daily limit with the
///     conditional update of the row of the day, and one active attempt a pair is kept by a unique index; every transition of
///     an attempt holds against the revision it was read at, and an ended attempt never changes again.
/// </summary>
internal sealed class CandidateRepository(NpgsqlDataSource database) : ICandidateRepository
{
    private const string UniqueViolation = "23505";

    private const string FromEvents = "FROM candidate_events e LEFT JOIN candidate_attempts a ON a.id = e.attempt_id AND e.decision = 'admitted'";

    public async Task<bool> RegisterProfileAsync(string version, string fingerprint, string content, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO candidate_profiles (version, fingerprint, content) VALUES (@Version, @Fingerprint, @Content::jsonb) ON CONFLICT (version) DO NOTHING",
            new { Version = version, Fingerprint = fingerprint, Content = content },
            cancellationToken: cancellationToken));
        string kept = await connection.ExecuteScalarAsync<string>(new CommandDefinition(
            "SELECT fingerprint FROM candidate_profiles WHERE version = @Version",
            new { Version = version },
            cancellationToken: cancellationToken)) ?? "";
        return kept == fingerprint;
    }

    public async Task<string?> ProfileAsync(string version, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        return await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT content::text FROM candidate_profiles WHERE version = @Version",
            new { Version = version },
            cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyList<CandidateEvent>> PendingAsync(int limit, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        return [.. (await connection.QueryAsync<CandidateEventDb>(new CommandDefinition(
            $"SELECT {CandidateRepositoryQueries.EventColumns} FROM candidate_events e WHERE e.decision = 'pending' ORDER BY e.available_at, e.idea_id LIMIT @Limit",
            new { Limit = limit },
            cancellationToken: cancellationToken))).Select(CandidateDbConverter.ToDomain)];
    }

    public async Task<IReadOnlyList<CandidateEvent>> GroupEventsAsync(string symbol, DateTimeOffset moment, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        return [.. (await connection.QueryAsync<CandidateEventDb>(new CommandDefinition(
            $"SELECT {CandidateRepositoryQueries.EventColumns} FROM candidate_events e WHERE e.symbol = @Symbol AND e.moment = @Moment ORDER BY e.available_at, e.idea_id",
            new { Symbol = symbol, Moment = moment },
            cancellationToken: cancellationToken))).Select(CandidateDbConverter.ToDomain)];
    }

    public async Task<(Guid? Representative, Guid? Attempt)?> GroupDecisionAsync(string symbol, DateTimeOffset moment, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        GroupRow? row = await connection.QuerySingleOrDefaultAsync<GroupRow>(new CommandDefinition(
            "SELECT representative_id AS \"Representative\", attempt_id AS \"Attempt\" FROM candidate_groups WHERE exchange = 'bybit' AND symbol = @Symbol AND moment = @Moment",
            new { Symbol = symbol, Moment = moment },
            cancellationToken: cancellationToken));
        return row is null ? null : (row.Representative, row.Attempt);
    }

    public async Task<CandidateDecisionResult> DecideAsync(CandidateGroupDecision decision, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            // The row of the group is the decision: a second writer waits for the first and finds it decided.
            Guid? created = await connection.ExecuteScalarAsync<Guid?>(new CommandDefinition(
                """
                INSERT INTO candidate_groups (id, symbol, moment, profile_version, first_available_at, decided_at, reason, representative_id, attempt_id)
                VALUES (@GroupId, @Symbol, @Moment, @ProfileVersion, @FirstAvailableAt, @DecidedAt, @Reason, @RepresentativeId, @AttemptId)
                ON CONFLICT (exchange, symbol, moment) DO NOTHING
                RETURNING id
                """,
                new
                {
                    decision.GroupId,
                    decision.Symbol,
                    decision.Moment,
                    decision.ProfileVersion,
                    decision.FirstAvailableAt,
                    decision.DecidedAt,
                    Reason = decision.Reason.Code,
                    decision.RepresentativeId,
                    AttemptId = decision.Attempt?.Id
                },
                transaction,
                cancellationToken: cancellationToken));
            if (created is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                (Guid? representative, Guid? held) = await GroupDecisionAsync(decision.Symbol, decision.Moment, cancellationToken) ?? (null, null);
                foreach (CandidateEventDecision item in decision.Events)
                {
                    await LateAsync(item.IdeaId, CandidateReasons.Late, representative, held, decision.DecidedAt, cancellationToken);
                }

                return CandidateDecisionResult.AlreadyDecided;
            }

            if (decision.Attempt is { } attempt)
            {
                bool busy = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                    "SELECT EXISTS (SELECT 1 FROM candidate_attempts WHERE symbol = @Symbol AND state IN ('waiting', 'open'))",
                    new { attempt.Symbol },
                    transaction,
                    cancellationToken: cancellationToken));
                if (busy)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return CandidateDecisionResult.PairBusy;
                }

                // The place of the day: the row of the day is locked by the update, so two admissions for the last place take
                // it one after the other and the second finds none.
                await connection.ExecuteAsync(new CommandDefinition(
                    "INSERT INTO candidate_days (day, used) VALUES (@Day::date, 0) ON CONFLICT (day) DO NOTHING",
                    new { Day = attempt.UtcDay.ToDateTime(TimeOnly.MinValue) },
                    transaction,
                    cancellationToken: cancellationToken));
                int? used = await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
                    "UPDATE candidate_days SET used = used + 1 WHERE day = @Day::date AND used < @Limit RETURNING used",
                    new { Day = attempt.UtcDay.ToDateTime(TimeOnly.MinValue), Limit = decision.DailyLimit },
                    transaction,
                    cancellationToken: cancellationToken));
                if (used is null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return CandidateDecisionResult.DailyLimit;
                }

                await connection.ExecuteAsync(new CommandDefinition(CandidateRepositoryQueries.InsertAttempt, CandidateDbConverter.Parameters(attempt), transaction, cancellationToken: cancellationToken));
            }

            foreach (CandidateEventDecision item in decision.Events)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    """
                    UPDATE candidate_events SET decision = @Decision, reason = @Reason, group_id = @GroupId, representative_id = @RepresentativeId,
                                                attempt_id = @AttemptId, decided_at = @DecidedAt
                    WHERE idea_id = @IdeaId AND decision = 'pending'
                    """,
                    new
                    {
                        item.IdeaId,
                        Decision = CandidateDbConverter.Decision(item.Decision),
                        Reason = item.Reason.Code,
                        decision.GroupId,
                        item.RepresentativeId,
                        AttemptId = decision.Attempt?.Id,
                        decision.DecidedAt
                    },
                    transaction,
                    cancellationToken: cancellationToken));
            }

            await transaction.CommitAsync(cancellationToken);
            return CandidateDecisionResult.Written;
        }
        catch (PostgresException exception) when (exception.SqlState == UniqueViolation)
        {
            // Another writer took the active place of the pair at the same moment.
            await transaction.RollbackAsync(CancellationToken.None);
            return exception.ConstraintName == "candidate_attempts_active_ux" ? CandidateDecisionResult.PairBusy : CandidateDecisionResult.AlreadyDecided;
        }
    }

    public async Task<bool> LateAsync(Guid ideaId, CandidateReason reason, Guid? representative, Guid? attempt, DateTimeOffset decidedAt, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        return await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE candidate_events e SET decision = 'late', reason = @Reason, representative_id = @Representative, attempt_id = @Attempt, decided_at = @DecidedAt,
                                          group_id = (SELECT g.id FROM candidate_groups g WHERE g.exchange = e.exchange AND g.symbol = e.symbol AND g.moment = e.moment)
            WHERE e.idea_id = @IdeaId AND e.decision = 'pending'
            """,
            new { IdeaId = ideaId, Reason = reason.Code, Representative = representative, Attempt = attempt, DecidedAt = decidedAt },
            cancellationToken: cancellationToken)) == 1;
    }

    public async Task<int> UsedAsync(DateOnly day, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        return await connection.ExecuteScalarAsync<int?>(new CommandDefinition(
            "SELECT used FROM candidate_days WHERE day = @Day::date",
            new { Day = day.ToDateTime(TimeOnly.MinValue) },
            cancellationToken: cancellationToken)) ?? 0;
    }

    public async Task<CandidateAttempt?> ActiveAsync(string symbol, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        CandidateAttemptDb? row = await connection.QuerySingleOrDefaultAsync<CandidateAttemptDb>(new CommandDefinition(
            $"SELECT {CandidateRepositoryQueries.AttemptColumns} FROM candidate_attempts a WHERE a.symbol = @Symbol AND a.state IN ('waiting', 'open')",
            new { Symbol = symbol },
            cancellationToken: cancellationToken));
        return row is null ? null : CandidateDbConverter.ToDomain(row);
    }

    public async Task<IReadOnlyList<CandidateAttempt>> AttemptsAsync(IReadOnlyCollection<CandidateAttemptState> states, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        return [.. (await connection.QueryAsync<CandidateAttemptDb>(new CommandDefinition(
            $"SELECT {CandidateRepositoryQueries.AttemptColumns} FROM candidate_attempts a WHERE a.state = ANY(@States) ORDER BY a.decided_at, a.id",
            new { States = states.Select(CandidateDbConverter.State).ToArray() },
            cancellationToken: cancellationToken))).Select(CandidateDbConverter.ToDomain)];
    }

    public async Task<CandidateAttempt?> FindAttemptAsync(Guid id, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        CandidateAttemptDb? row = await connection.QuerySingleOrDefaultAsync<CandidateAttemptDb>(new CommandDefinition(
            $"SELECT {CandidateRepositoryQueries.AttemptColumns} FROM candidate_attempts a WHERE a.id = @Id",
            new { Id = id },
            cancellationToken: cancellationToken));
        return row is null ? null : CandidateDbConverter.ToDomain(row);
    }

    public async Task<bool> SaveAttemptAsync(CandidateAttempt attempt, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        bool saved = await connection.ExecuteAsync(new CommandDefinition(CandidateRepositoryQueries.SaveAttempt, CandidateDbConverter.Parameters(attempt), cancellationToken: cancellationToken)) == 1;
        if (saved)
        {
            attempt.Revision++;
        }

        return saved;
    }

    public async Task<bool> AnyWorkAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        return await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM candidate_events WHERE decision = 'pending') OR EXISTS (SELECT 1 FROM candidate_attempts WHERE state IN ('waiting', 'open'))",
            cancellationToken: cancellationToken));
    }

    public async Task<ListPage<CandidateRow>> ListAsync(CandidateListQuery query, CancellationToken cancellationToken)
    {
        var parameters = new DynamicParameters();
        string where = Where(query, parameters);
        parameters.Add("Limit", query.PageSize);
        parameters.Add("Offset", query.Offset);
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        int total = await connection.ExecuteScalarAsync<int>(new CommandDefinition($"SELECT count(*) {FromEvents} WHERE {where}", parameters, cancellationToken: cancellationToken));
        string sql =
            $"""
             SELECT {CandidateRepositoryQueries.EventColumns},
                    COALESCE(s.name, i.strategy_name, '') AS "StrategyName",
                    ARRAY(SELECT r.idea_id FROM candidate_events r WHERE r.exchange = e.exchange AND r.symbol = e.symbol AND r.moment = e.moment AND r.idea_id <> e.idea_id
                          ORDER BY r.available_at, r.idea_id) AS "Related"
             {FromEvents} LEFT JOIN ideas i ON i.id = e.idea_id LEFT JOIN strategies s ON s.id = e.strategy_id
             WHERE {where}
             ORDER BY e.available_at DESC, e.idea_id
             LIMIT @Limit OFFSET @Offset
             """;
        CandidateEventDb[] rows = [.. await connection.QueryAsync<CandidateEventDb>(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken))];
        Guid[] attemptIds = [.. rows.Where(row => row.AttemptId is not null).Select(row => row.AttemptId!.Value).Distinct()];
        Dictionary<Guid, CandidateAttempt> attempts = attemptIds.Length == 0
            ? []
            : (await connection.QueryAsync<CandidateAttemptDb>(new CommandDefinition(
                $"SELECT {CandidateRepositoryQueries.AttemptColumns} FROM candidate_attempts a WHERE a.id = ANY(@Ids)",
                new { Ids = attemptIds },
                cancellationToken: cancellationToken))).Select(CandidateDbConverter.ToDomain).ToDictionary(attempt => attempt.Id);
        return new ListPage<CandidateRow>(
            [.. rows.Select(row => new CandidateRow(
                CandidateDbConverter.ToDomain(row),
                row.StrategyName ?? "",
                row.Related ?? [],
                row.AttemptId is { } id && attempts.TryGetValue(id, out CandidateAttempt? attempt) ? attempt : null))],
            total,
            query.Page,
            query.PageSize);
    }

    // The funnel of the events of the choices: the decisions by kind, and the attempts of the admitted ones — counted once, by
    // the representative —, the result over the closed positions only: one short of data has none. The averages and sums
    // are rounded to ten places: the results are kept with the 28 digits of a .NET decimal, and an average of them by
    // PostgreSQL has more digits than a decimal holds, which failed the summary in production (v41).
    private const string Funnel =
        """
        count(*)::int AS "Ideas",
        count(DISTINCT e.symbol || '|' || e.moment::text)::int AS "Groups",
        (count(*) FILTER (WHERE e.decision = 'pending'))::int AS "Pending",
        (count(*) FILTER (WHERE e.decision = 'admitted'))::int AS "Admitted",
        (count(*) FILTER (WHERE e.decision = 'skipped'))::int AS "Skipped",
        (count(*) FILTER (WHERE e.decision = 'duplicate'))::int AS "Duplicates",
        (count(*) FILTER (WHERE e.decision = 'conflict'))::int AS "Conflicts",
        (count(*) FILTER (WHERE e.decision = 'late'))::int AS "Late",
        (count(a.id) FILTER (WHERE a.state = 'waiting'))::int AS "Waiting",
        (count(a.id) FILTER (WHERE a.entry_price IS NOT NULL))::int AS "Filled",
        (count(a.id) FILTER (WHERE a.state = 'unfilled'))::int AS "Unfilled",
        (count(a.id) FILTER (WHERE a.state = 'expired'))::int AS "Expired",
        (count(a.id) FILTER (WHERE a.state = 'open'))::int AS "Open",
        (count(a.id) FILTER (WHERE a.state = 'closed'))::int AS "Closed",
        (count(a.id) FILTER (WHERE a.state = 'insufficient'))::int AS "Insufficient",
        round(sum(a.net) FILTER (WHERE a.state = 'closed'), 10) AS "SumNet",
        round(avg(a.net) FILTER (WHERE a.state = 'closed'), 10) AS "MeanNet",
        round(avg(a.net_bps) FILTER (WHERE a.state = 'closed'), 10) AS "MeanNetBps",
        round(avg(a.net_r) FILTER (WHERE a.state = 'closed'), 10) AS "MeanNetR",
        round(sum(a.net - a.reserve) FILTER (WHERE a.state = 'closed'), 10) AS "SumNetAfterReserve",
        (count(a.id) FILTER (WHERE a.state = 'closed' AND a.net > 0))::int AS "Wins"
        """;

    public async Task<CandidateSummary> SummaryAsync(CandidateListQuery query, CancellationToken cancellationToken)
    {
        var parameters = new DynamicParameters();
        string where = Where(query with { State = null }, parameters);
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        CandidateFunnel funnel = await connection.QuerySingleAsync<CandidateFunnel>(new CommandDefinition($"SELECT {Funnel} {FromEvents} WHERE {where}", parameters, cancellationToken: cancellationToken));
        IEnumerable<VersionRow> versions = await connection.QueryAsync<VersionRow>(new CommandDefinition(
            $"SELECT e.profile_version AS \"Version\", {Funnel} {FromEvents} WHERE {where} GROUP BY e.profile_version ORDER BY max(e.available_at) DESC",
            parameters,
            cancellationToken: cancellationToken));
        IEnumerable<ComboRow> combos = await connection.QueryAsync<ComboRow>(new CommandDefinition(
            $"""
             SELECT e.strategy_id AS "StrategyId", max(COALESCE(s.name, i.strategy_name, '')) AS "StrategyName", e.strategy_version AS "StrategyVersion",
                    e.timeframe AS "Timeframe", e.side AS "Side", {Funnel}
             {FromEvents} LEFT JOIN ideas i ON i.id = e.idea_id LEFT JOIN strategies s ON s.id = e.strategy_id
             WHERE {where}
             GROUP BY e.strategy_id, e.strategy_version, e.timeframe, e.side
             ORDER BY count(*) DESC, 2, 3, 4, 5
             """,
            parameters,
            cancellationToken: cancellationToken));
        IEnumerable<CandidateReasonCount> reasons = await connection.QueryAsync<CandidateReasonCount>(new CommandDefinition(
            $"""
             SELECT r.code AS "Code", count(*)::int AS "Count" FROM (
                 SELECT e.reason AS code {FromEvents} WHERE {where} AND e.decision NOT IN ('pending', 'admitted')
                 UNION ALL
                 SELECT a.reason AS code {FromEvents} WHERE {where} AND a.state IN ('unfilled', 'expired', 'insufficient')
             ) r WHERE r.code IS NOT NULL GROUP BY r.code ORDER BY count(*) DESC, r.code
             """,
            parameters,
            cancellationToken: cancellationToken));
        return new CandidateSummary(
            funnel,
            [.. versions.Select(row => new CandidateVersionSummary(row.Version, row))],
            [.. combos.Select(row => new CandidateSummaryRow(row.StrategyId, row.StrategyName, row.StrategyVersion, row.Timeframe, row.Side == "long" ? EntrySide.Long : EntrySide.Short, row))],
            [.. reasons]);
    }

    public async Task<IReadOnlyList<string>> VersionsAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await database.OpenConnectionAsync(cancellationToken);
        return [.. await connection.QueryAsync<string>(new CommandDefinition("SELECT version FROM candidate_profiles ORDER BY created_at DESC, version", cancellationToken: cancellationToken))];
    }

    private static string Where(CandidateListQuery query, DynamicParameters parameters)
    {
        List<string> parts = ["TRUE"];
        if (query.From is { } from)
        {
            parameters.Add("From", from);
            parts.Add("e.available_at >= @From");
        }

        if (query.To is { } to)
        {
            parameters.Add("To", to);
            parts.Add("e.available_at < @To");
        }

        if (!string.IsNullOrEmpty(query.Version))
        {
            parameters.Add("Version", query.Version);
            parts.Add("e.profile_version = @Version");
        }

        if (query.StrategyId is { } strategy)
        {
            parameters.Add("StrategyId", strategy);
            parts.Add("e.strategy_id = @StrategyId");
        }

        if (query.StrategyVersion is { } version)
        {
            parameters.Add("StrategyVersion", version);
            parts.Add("e.strategy_version = @StrategyVersion");
        }

        if (!string.IsNullOrEmpty(query.Timeframe))
        {
            parameters.Add("Timeframe", query.Timeframe);
            parts.Add("e.timeframe = @Timeframe");
        }

        if (query.Side is { } side)
        {
            parameters.Add("Side", CandidateDbConverter.Side(side));
            parts.Add("e.side = @Side");
        }

        if (query.State is { } state)
        {
            parts.Add(state switch
            {
                CandidateRowState.Pending => "e.decision = 'pending'",
                CandidateRowState.Rejected => "e.decision IN ('skipped', 'duplicate', 'conflict', 'late')",
                CandidateRowState.Waiting => "a.state = 'waiting'",
                CandidateRowState.Open => "a.state = 'open'",
                CandidateRowState.Closed => "a.state = 'closed'",
                CandidateRowState.Unfilled => "a.state IN ('unfilled', 'expired')",
                _ => "a.state = 'insufficient'"
            });
        }

        return string.Join(" AND ", parts);
    }

    private sealed class GroupRow
    {
        public Guid? Representative { get; init; }

        public Guid? Attempt { get; init; }
    }

    private sealed record VersionRow : CandidateFunnel
    {
        public string Version { get; init; } = "";
    }

    private sealed record ComboRow : CandidateFunnel
    {
        public Guid StrategyId { get; init; }

        public string StrategyName { get; init; } = "";

        public int StrategyVersion { get; init; }

        public string Timeframe { get; init; } = "";

        public string Side { get; init; } = "";
    }
}
