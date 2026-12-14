using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202612040001)]
public sealed class AddMarketPairWindowsMigration : Migration
{
    // The windows of 1 to 24 hours of the snapshot of a pair (change add-pair-window-stats, design.md, decision 5): an array
    // of seven objects; empty for the rows before it, which the next snapshot writes again.
    public override void Up()
    {
        Execute.Sql("ALTER TABLE market_pairs ADD COLUMN windows jsonb NULL");
    }

    public override void Down()
    {
        Execute.Sql("ALTER TABLE market_pairs DROP COLUMN windows");
    }
}
