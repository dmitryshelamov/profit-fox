using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202612030101)]
public sealed class AllowManualTradesMigration : Migration
{
    // Change add-manual-trades (design.md, decision 1): a trade entered by hand without an idea keeps the fields of the idea
    // empty, and maybe its end. The checks hold the rest: the fields of the idea all given or all empty, a trade without an
    // idea only on Bybit, and a trade by an idea always with an end. Every row before it is a trade by an idea and passes them.
    public override void Up()
    {
        Execute.Sql(
            """
            ALTER TABLE trades
                ALTER COLUMN idea_id DROP NOT NULL,
                ALTER COLUMN strategy_id DROP NOT NULL,
                ALTER COLUMN strategy_name DROP NOT NULL,
                ALTER COLUMN strategy_version DROP NOT NULL,
                ALTER COLUMN timeframe DROP NOT NULL,
                ALTER COLUMN idea_moment DROP NOT NULL,
                ALTER COLUMN idea_until DROP NOT NULL,
                ALTER COLUMN until DROP NOT NULL,
                ALTER COLUMN idea_entry DROP NOT NULL,
                ADD CONSTRAINT trades_idea_fields_check CHECK (
                    (idea_id IS NOT NULL AND strategy_id IS NOT NULL AND strategy_name IS NOT NULL AND strategy_version IS NOT NULL
                        AND timeframe IS NOT NULL AND idea_moment IS NOT NULL AND idea_until IS NOT NULL AND idea_entry IS NOT NULL)
                    OR (idea_id IS NULL AND strategy_id IS NULL AND strategy_name IS NULL AND strategy_version IS NULL
                        AND timeframe IS NULL AND idea_moment IS NULL AND idea_until IS NULL AND idea_entry IS NULL)),
                ADD CONSTRAINT trades_manual_check CHECK (idea_id IS NOT NULL OR exchange = 'bybit'),
                ADD CONSTRAINT trades_until_check CHECK (idea_id IS NULL OR until IS NOT NULL);
            """);
    }

    // Back only while there is no trade by hand: SET NOT NULL fails on one.
    public override void Down()
    {
        Execute.Sql(
            """
            ALTER TABLE trades
                DROP CONSTRAINT trades_until_check,
                DROP CONSTRAINT trades_manual_check,
                DROP CONSTRAINT trades_idea_fields_check,
                ALTER COLUMN idea_entry SET NOT NULL,
                ALTER COLUMN until SET NOT NULL,
                ALTER COLUMN idea_until SET NOT NULL,
                ALTER COLUMN idea_moment SET NOT NULL,
                ALTER COLUMN timeframe SET NOT NULL,
                ALTER COLUMN strategy_version SET NOT NULL,
                ALTER COLUMN strategy_name SET NOT NULL,
                ALTER COLUMN strategy_id SET NOT NULL,
                ALTER COLUMN idea_id SET NOT NULL;
            """);
    }
}
