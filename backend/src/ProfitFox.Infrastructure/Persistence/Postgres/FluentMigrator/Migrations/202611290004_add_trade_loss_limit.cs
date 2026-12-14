using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202611290004)]
public sealed class AddTradeLossLimitMigration : Migration
{
    // The stop of the idea of a trade, the limit of the loss its stop was counted by and the mark of a stop counted anew and
    // not on the exchange yet (change apply-loss-limit-to-open-trades, design.md, decisions 1 and 8). A trade waiting for its
    // entry or open gets the stop of its idea: its own stop when it is the stop of the idea; otherwise the stop of its idea
    // still there, counted as EntryCalculator.Levels does from the entry the idea showed at the click; none without the idea.
    // No trade knows its limit, so the Worker counts every one anew by the limit of the settings.
    public override void Up()
    {
        Execute.Sql(
            """
            ALTER TABLE trades
                ADD COLUMN idea_stop numeric NULL,
                ADD COLUMN loss_limit numeric NULL,
                ADD COLUMN stop_moved boolean NOT NULL DEFAULT false;

            UPDATE trades SET idea_stop = stop WHERE state IN ('pending', 'open') AND stop_source = 'idea';

            UPDATE trades t
            SET idea_stop = t.idea_entry * (1 - (CASE WHEN i.side = 'long' THEN 1 ELSE -1 END) * i.stop::numeric)
            FROM ideas i
            WHERE t.idea_id = i.id AND t.state IN ('pending', 'open') AND t.stop_source = 'limit' AND i.stop IS NOT NULL;
            """);
    }

    public override void Down()
    {
        Execute.Sql(
            """
            ALTER TABLE trades
                DROP COLUMN stop_moved,
                DROP COLUMN loss_limit,
                DROP COLUMN idea_stop;
            """);
    }
}
