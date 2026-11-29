using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202611290001)]
public sealed class AddProfitProtectionSettingsMigration : Migration
{
    // The switch and the plan of the protection of the profit in the settings of the risk module (change
    // add-profit-protection, design.md, decision 2): the switch off for a row saved before, the triggers and the distance in
    // percent, the levels as a list of {trigger, share}; empty columns are parts not set.
    public override void Up()
    {
        Execute.Sql(
            """
            ALTER TABLE trade_settings
                ADD COLUMN profit_protection boolean NOT NULL DEFAULT false,
                ADD COLUMN breakeven_trigger numeric NULL,
                ADD COLUMN profit_levels jsonb NULL,
                ADD COLUMN trailing_trigger numeric NULL,
                ADD COLUMN trailing_distance numeric NULL;
            """);
    }

    public override void Down()
    {
        Execute.Sql(
            """
            ALTER TABLE trade_settings
                DROP COLUMN trailing_distance,
                DROP COLUMN trailing_trigger,
                DROP COLUMN profit_levels,
                DROP COLUMN breakeven_trigger,
                DROP COLUMN profit_protection;
            """);
    }
}
