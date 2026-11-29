using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202611290003)]
public sealed class AddTradeIdeaUntilMigration : Migration
{
    // The end of the idea of a trade beside its own end, which the owner may move (change add-trade-window, design.md,
    // decision 2): a trade written before has never had its end moved, so its end is the end of its idea.
    public override void Up()
    {
        Execute.Sql(
            """
            ALTER TABLE trades ADD COLUMN idea_until timestamptz NULL;
            UPDATE trades SET idea_until = until;
            ALTER TABLE trades ALTER COLUMN idea_until SET NOT NULL;
            """);
    }

    public override void Down()
    {
        Execute.Sql("ALTER TABLE trades DROP COLUMN idea_until;");
    }
}
