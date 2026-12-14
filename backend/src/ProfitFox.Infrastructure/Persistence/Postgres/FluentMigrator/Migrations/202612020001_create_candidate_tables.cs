using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202612020001)]
public sealed class CreateCandidateTablesMigration : Migration
{
    // The journal of the shadow selection (change add-idea-candidate-shadow, design.md, decisions 1–4), added beside the
    // ideas without changing them: the profiles by version with their content, one event an idea of the pilot, one group a
    // pair and a signal candle, the virtual attempts with their positions — one active a pair —, the places taken of the
    // limits of the UTC days, and the lease of the processor with the state of the pilot. The tables start empty, so the
    // pilot is off after the migration.
    public override void Up()
    {
        Execute.Sql(
            """
            CREATE TABLE candidate_profiles (
                version text NOT NULL,
                fingerprint text NOT NULL,
                content jsonb NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now(),
                CONSTRAINT candidate_profiles_pk PRIMARY KEY (version)
            );

            CREATE TABLE candidate_groups (
                id uuid NOT NULL,
                exchange text NOT NULL DEFAULT 'bybit',
                symbol text NOT NULL,
                moment timestamptz NOT NULL,
                profile_version text NOT NULL,
                first_available_at timestamptz NOT NULL,
                decided_at timestamptz NOT NULL,
                reason text NOT NULL,
                representative_id uuid NULL,
                attempt_id uuid NULL,
                CONSTRAINT candidate_groups_pk PRIMARY KEY (id),
                CONSTRAINT candidate_groups_profile_fk FOREIGN KEY (profile_version) REFERENCES candidate_profiles (version)
            );

            CREATE UNIQUE INDEX candidate_groups_candle_ux ON candidate_groups (exchange, symbol, moment);

            CREATE TABLE candidate_events (
                idea_id uuid NOT NULL,
                profile_version text NOT NULL,
                exchange text NOT NULL DEFAULT 'bybit',
                symbol text NOT NULL,
                side text NOT NULL,
                strategy_id uuid NOT NULL,
                strategy_version integer NOT NULL,
                timeframe text NOT NULL,
                moment timestamptz NOT NULL,
                available_at timestamptz NOT NULL,
                score numeric NOT NULL,
                priority integer NOT NULL,
                decision text NOT NULL DEFAULT 'pending',
                reason text NULL,
                group_id uuid NULL,
                representative_id uuid NULL,
                attempt_id uuid NULL,
                decided_at timestamptz NULL,
                CONSTRAINT candidate_events_pk PRIMARY KEY (idea_id),
                CONSTRAINT candidate_events_idea_fk FOREIGN KEY (idea_id) REFERENCES ideas (id),
                CONSTRAINT candidate_events_profile_fk FOREIGN KEY (profile_version) REFERENCES candidate_profiles (version),
                CONSTRAINT candidate_events_side_ck CHECK (side IN ('long', 'short')),
                CONSTRAINT candidate_events_decision_ck CHECK (decision IN ('pending', 'admitted', 'skipped', 'duplicate', 'conflict', 'late'))
            );

            CREATE INDEX candidate_events_pending_ix ON candidate_events (available_at) WHERE decision = 'pending';

            CREATE INDEX candidate_events_candle_ix ON candidate_events (symbol, moment);

            CREATE INDEX candidate_events_available_ix ON candidate_events (available_at DESC, idea_id);

            CREATE TABLE candidate_attempts (
                id uuid NOT NULL,
                group_id uuid NOT NULL,
                idea_id uuid NOT NULL,
                profile_version text NOT NULL,
                symbol text NOT NULL,
                side text NOT NULL,
                utc_day date NOT NULL,
                state text NOT NULL,
                revision integer NOT NULL DEFAULT 0,
                quantity numeric NOT NULL,
                reference_price numeric NOT NULL,
                stop_price numeric NOT NULL,
                target_price numeric NOT NULL,
                until timestamptz NOT NULL,
                decided_at timestamptz NOT NULL,
                due_at timestamptz NOT NULL,
                deadline timestamptz NOT NULL,
                decision_bid numeric NULL,
                decision_ask numeric NULL,
                decision_price numeric NULL,
                decision_book_at timestamptz NULL,
                entry_requested_at timestamptz NULL,
                entry_exchange_at timestamptz NULL,
                entry_received_at timestamptz NULL,
                entry_price numeric NULL,
                entry_best numeric NULL,
                checked_until timestamptz NULL,
                exit_reason text NULL,
                ambiguous boolean NOT NULL DEFAULT false,
                trigger_at timestamptz NULL,
                exit_requested_at timestamptz NULL,
                exit_exchange_at timestamptz NULL,
                exit_received_at timestamptz NULL,
                exit_price numeric NULL,
                gross numeric NULL,
                fees numeric NULL,
                funding numeric NULL,
                net numeric NULL,
                net_bps numeric NULL,
                net_r numeric NULL,
                reserve numeric NULL,
                reason text NULL,
                finished_at timestamptz NULL,
                requests integer NOT NULL DEFAULT 0,
                CONSTRAINT candidate_attempts_pk PRIMARY KEY (id),
                CONSTRAINT candidate_attempts_group_fk FOREIGN KEY (group_id) REFERENCES candidate_groups (id),
                CONSTRAINT candidate_attempts_profile_fk FOREIGN KEY (profile_version) REFERENCES candidate_profiles (version),
                CONSTRAINT candidate_attempts_side_ck CHECK (side IN ('long', 'short')),
                CONSTRAINT candidate_attempts_state_ck CHECK (state IN ('waiting', 'open', 'closed', 'unfilled', 'expired', 'insufficient')),
                CONSTRAINT candidate_attempts_exit_reason_ck CHECK (exit_reason IS NULL OR exit_reason IN ('stop', 'target', 'time')),
                CONSTRAINT candidate_attempts_result_ck CHECK (state = 'closed' OR net IS NULL)
            );

            CREATE UNIQUE INDEX candidate_attempts_group_ux ON candidate_attempts (group_id);

            CREATE UNIQUE INDEX candidate_attempts_active_ux ON candidate_attempts (symbol) WHERE state IN ('waiting', 'open');

            CREATE INDEX candidate_attempts_state_ix ON candidate_attempts (state, decided_at);

            CREATE TABLE candidate_days (
                day date NOT NULL,
                used integer NOT NULL,
                CONSTRAINT candidate_days_pk PRIMARY KEY (day),
                CONSTRAINT candidate_days_used_ck CHECK (used >= 0)
            );

            CREATE TABLE candidate_lease (
                name text NOT NULL,
                worker text NOT NULL,
                until timestamptz NOT NULL,
                enabled boolean NOT NULL,
                version text NULL,
                reported_at timestamptz NOT NULL,
                CONSTRAINT candidate_lease_pk PRIMARY KEY (name)
            );
            """);
    }

    public override void Down()
    {
        Execute.Sql(
            """
            DROP TABLE candidate_lease;
            DROP TABLE candidate_days;
            DROP TABLE candidate_attempts;
            DROP TABLE candidate_events;
            DROP TABLE candidate_groups;
            DROP TABLE candidate_profiles;
            """);
    }
}
