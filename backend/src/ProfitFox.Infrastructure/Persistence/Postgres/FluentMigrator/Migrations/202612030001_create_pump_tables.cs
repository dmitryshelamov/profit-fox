using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202612030001)]
public sealed class CreatePumpTablesMigration : Migration
{
    // The events of the pump and their settings (change add-pump-events, design.md, decision 6). An event is kept without a
    // term, a pair and a moment once: the unique index serves the read of the last event of a pair too. A plain table, not a
    // hypertable — about two rows a day. The settings are one row with the id 1, in the units of the form; no row until the
    // first save, the defaults of the code are read then.
    public override void Up()
    {
        Execute.Sql(
            """
            CREATE TABLE pump_events (
                id bigint GENERATED ALWAYS AS IDENTITY,
                symbol text NOT NULL,
                moment timestamptz NOT NULL,
                price numeric NOT NULL,
                rise numeric NOT NULL,
                turnover numeric NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now(),
                CONSTRAINT pump_events_pk PRIMARY KEY (id)
            );

            CREATE UNIQUE INDEX pump_events_symbol_moment_ux ON pump_events (symbol, moment);

            CREATE TABLE pump_settings (
                id smallint NOT NULL,
                enabled boolean NOT NULL,
                rise_percent numeric(5, 1) NOT NULL,
                window_hours integer NOT NULL,
                turnover_usdt bigint NOT NULL,
                pause_hours integer NOT NULL,
                shown_hours integer NOT NULL,
                updated_at timestamptz NOT NULL,
                CONSTRAINT pump_settings_pk PRIMARY KEY (id),
                CONSTRAINT pump_settings_one_ck CHECK (id = 1)
            );
            """);
    }

    public override void Down()
    {
        Execute.Sql("DROP TABLE pump_settings; DROP TABLE pump_events;");
    }
}
