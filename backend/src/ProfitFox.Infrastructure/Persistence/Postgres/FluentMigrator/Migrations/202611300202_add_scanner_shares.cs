using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202611300202)]
public sealed class AddScannerSharesMigration : Migration
{
    // Change add-moex-ideas (design.md, decision 8): the trading of the shares and their warm-up by timeframe as the holder of
    // the lease tells them, as one document; null while no strategy is enabled on the shares.
    public override void Up()
    {
        Execute.Sql("ALTER TABLE scanner_lease ADD COLUMN shares jsonb NULL;");
    }

    public override void Down()
    {
        Execute.Sql("ALTER TABLE scanner_lease DROP COLUMN shares;");
    }
}
