using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202612010001)]
public sealed class AddTradeOrderMomentsMigration : Migration
{
    // Change add-trade-events (design.md, decision 1): when the exchange took an order and when it ended — filled, refused or
    // cancelled —, written by the store in the write that changes its state. The orders written before have neither.
    public override void Up()
    {
        Execute.Sql(
            """
            ALTER TABLE trade_orders
                ADD COLUMN sent_at timestamptz NULL,
                ADD COLUMN ended_at timestamptz NULL;
            """);
    }

    public override void Down()
    {
        Execute.Sql(
            """
            ALTER TABLE trade_orders
                DROP COLUMN sent_at,
                DROP COLUMN ended_at;
            """);
    }
}
