namespace ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Candidates.Queries;

/// <summary>
///     The statements on the journal of candidates (change add-idea-candidate-shadow, design.md, decisions 1–4; the books of
///     the moments and the trigger trade of change use-live-book-in-candidate-pilot, design.md, decision 5).
/// </summary>
internal static class CandidateRepositoryQueries
{
    // One event an idea, written with its first insert, only while the stored profile of its version has its fingerprint.
    public const string InsertEvent =
        """
        INSERT INTO candidate_events (idea_id, profile_version, symbol, side, strategy_id, strategy_version, timeframe, moment, available_at, score, priority)
        SELECT @IdeaId, @ProfileVersion, @Symbol, @Side, @StrategyId, @StrategyVersion, @Timeframe, @Moment, @AvailableAt, @Score, @Priority
        WHERE EXISTS (SELECT 1 FROM candidate_profiles p WHERE p.version = @ProfileVersion AND p.fingerprint = @Fingerprint)
        ON CONFLICT DO NOTHING
        """;

    public const string EventColumns =
        """
        e.idea_id AS "IdeaId", e.profile_version AS "ProfileVersion", e.symbol AS "Symbol", e.side AS "Side", e.strategy_id AS "StrategyId",
        e.strategy_version AS "StrategyVersion", e.timeframe AS "Timeframe", e.moment AS "Moment", e.available_at AS "AvailableAt", e.score AS "Score",
        e.priority AS "Priority", e.decision AS "Decision", e.reason AS "ReasonCode", e.group_id AS "GroupId", e.representative_id AS "RepresentativeId",
        e.attempt_id AS "AttemptId", e.decided_at AS "DecidedAt"
        """;

    public const string AttemptColumns =
        """
        a.id AS "Id", a.group_id AS "GroupId", a.idea_id AS "IdeaId", a.profile_version AS "ProfileVersion", a.symbol AS "Symbol", a.side AS "Side",
        a.utc_day AS "UtcDay", a.state AS "State", a.revision AS "Revision", a.quantity AS "Quantity", a.reference_price AS "ReferencePrice",
        a.stop_price AS "StopPrice", a.target_price AS "TargetPrice", a.until AS "Until", a.funding_interval_minutes AS "FundingIntervalMinutes", a.decided_at AS "DecidedAt", a.due_at AS "DueAt",
        a.deadline AS "Deadline", a.decision_bid AS "DecisionBid", a.decision_ask AS "DecisionAsk", a.decision_price AS "DecisionPrice",
        a.decision_book_at AS "DecisionBookAt", a.decision_book::text AS "DecisionBook", a.entry_requested_at AS "EntryRequestedAt", a.entry_exchange_at AS "EntryExchangeAt",
        a.entry_received_at AS "EntryReceivedAt", a.entry_price AS "EntryPrice", a.entry_best AS "EntryBest", a.entry_book::text AS "EntryBook", a.checked_until AS "CheckedUntil",
        a.watched_until AS "WatchedUntil",
        a.exit_reason AS "ExitReason", a.ambiguous AS "Ambiguous", a.trigger_at AS "TriggerAt", a.trigger_price AS "TriggerPrice", a.exit_requested_at AS "ExitRequestedAt",
        a.exit_exchange_at AS "ExitExchangeAt", a.exit_received_at AS "ExitReceivedAt", a.exit_price AS "ExitPrice", a.exit_book::text AS "ExitBook", a.gross AS "Gross",
        a.fees AS "Fees", a.funding AS "Funding", a.net AS "Net", a.net_bps AS "NetBps", a.net_r AS "NetR", a.reserve AS "Reserve",
        a.reason AS "ReasonCode", a.finished_at AS "FinishedAt", a.requests AS "Requests"
        """;

    public const string InsertAttempt =
        """
        INSERT INTO candidate_attempts (id, group_id, idea_id, profile_version, symbol, side, utc_day, state, revision, quantity, reference_price,
                                        stop_price, target_price, until, funding_interval_minutes, decided_at, due_at, deadline, decision_bid, decision_ask, decision_price,
                                        decision_book_at, decision_book, requests)
        VALUES (@Id, @GroupId, @IdeaId, @ProfileVersion, @Symbol, @Side, @UtcDay, @State, 0, @Quantity, @ReferencePrice,
                @StopPrice, @TargetPrice, @Until, @FundingIntervalMinutes, @DecidedAt, @DueAt, @Deadline, @DecisionBid, @DecisionAsk, @DecisionPrice,
                @DecisionBookAt, @DecisionBook::jsonb, @Requests)
        """;

    // A transition holds once: against the revision it was read at.
    public const string SaveAttempt =
        """
        UPDATE candidate_attempts SET state = @State, revision = revision + 1, entry_requested_at = @EntryRequestedAt, entry_exchange_at = @EntryExchangeAt,
                                      entry_received_at = @EntryReceivedAt, entry_price = @EntryPrice, entry_best = @EntryBest,
                                      entry_book = @EntryBook::jsonb, checked_until = @CheckedUntil, watched_until = @WatchedUntil, exit_reason = @ExitReason, ambiguous = @Ambiguous, trigger_at = @TriggerAt,
                                      trigger_price = @TriggerPrice, exit_requested_at = @ExitRequestedAt, exit_exchange_at = @ExitExchangeAt, exit_received_at = @ExitReceivedAt,
                                      exit_price = @ExitPrice, exit_book = @ExitBook::jsonb, gross = @Gross, fees = @Fees, funding = @Funding, net = @Net, net_bps = @NetBps,
                                      net_r = @NetR, reserve = @Reserve, reason = @ReasonCode, finished_at = @FinishedAt, requests = @Requests
        WHERE id = @Id AND revision = @Revision AND state IN ('waiting', 'open')
        """;
}
