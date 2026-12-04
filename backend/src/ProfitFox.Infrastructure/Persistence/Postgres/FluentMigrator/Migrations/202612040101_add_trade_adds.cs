using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202612040101)]
public sealed class AddTradeAddsMigration : Migration
{
    // Change add-to-trade (design.md, Migration Plan): the price the limit of the loss of a trade is counted from — the price
    // of the click for every trade before it — and the sum of its adds; an add to the position keeps its sum, the price at the
    // click of the owner, the quantity filled with the mean price of its fills, and whether the trade counted its stop and
    // plan anew after its fills. Down forgets the adds: their
    // fills stay with the trade as its entry.
    public override void Up()
    {
        Execute.Sql(
            """
            ALTER TABLE trades
                ADD COLUMN limit_base numeric,
                ADD COLUMN added_amount numeric NOT NULL DEFAULT 0;
            UPDATE trades SET limit_base = click_price;
            ALTER TABLE trades ALTER COLUMN limit_base SET NOT NULL;
            ALTER TABLE trade_orders
                ADD COLUMN amount numeric NULL,
                ADD COLUMN click_price numeric NULL,
                ADD COLUMN add_settled boolean NOT NULL DEFAULT true,
                ADD COLUMN filled numeric NULL,
                DROP CONSTRAINT trade_orders_purpose_check,
                ADD CONSTRAINT trade_orders_purpose_check CHECK (purpose IN ('entry', 'close', 'milestone', 'stop', 'target', 'add'));
            """);
    }

    public override void Down()
    {
        Execute.Sql(
            """
            DELETE FROM trade_orders WHERE purpose = 'add';
            ALTER TABLE trade_orders
                DROP CONSTRAINT trade_orders_purpose_check,
                ADD CONSTRAINT trade_orders_purpose_check CHECK (purpose IN ('entry', 'close', 'milestone', 'stop', 'target')),
                DROP COLUMN filled, DROP COLUMN add_settled, DROP COLUMN click_price, DROP COLUMN amount;
            ALTER TABLE trades DROP COLUMN added_amount, DROP COLUMN limit_base;
            """);
    }
}
