using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202611300001)]
public sealed class AddTradeHandStopMigration : Migration
{
    // Change hand-stop-over-loss-limit (design.md, decision 8): the stop of a trade may be set by hand, a third source of the
    // stop. Down reads a stop set by hand as the stop of the idea: the next pass of the trading Worker counts it anew by the
    // limit of the loss, as before the change.
    public override void Up()
    {
        Execute.Sql(
            """
            ALTER TABLE trades
                DROP CONSTRAINT trades_stop_source_check,
                ADD CONSTRAINT trades_stop_source_check CHECK (stop_source IN ('idea', 'limit', 'hand'));
            """);
    }

    public override void Down()
    {
        Execute.Sql(
            """
            UPDATE trades SET stop_source = 'idea' WHERE stop_source = 'hand';
            ALTER TABLE trades
                DROP CONSTRAINT trades_stop_source_check,
                ADD CONSTRAINT trades_stop_source_check CHECK (stop_source IN ('idea', 'limit'));
            """);
    }
}
