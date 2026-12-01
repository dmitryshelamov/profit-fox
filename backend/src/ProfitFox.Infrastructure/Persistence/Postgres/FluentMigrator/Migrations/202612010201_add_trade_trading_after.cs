using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202612010201)]
public sealed class AddTradeTradingAfterMigration : Migration
{
    // Change edit-share-trade-stop-and-end (design.md, decision 4): the own duration of a trade on a share in trading time
    // from the moment of its idea, once the owner moved its end; null while it ends by the duration of its idea, and for every
    // trade of before. Code of before does not read it: such a trade then closes by the end of its idea.
    public override void Up()
    {
        Execute.Sql("ALTER TABLE trades ADD COLUMN trading_after interval NULL;");
    }

    public override void Down()
    {
        Execute.Sql("ALTER TABLE trades DROP COLUMN trading_after;");
    }
}
