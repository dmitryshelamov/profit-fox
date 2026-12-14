using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202611290005)]
public sealed class AddTradeStopRefusalMigration : Migration
{
    // Change edit-trade-stop-and-plan (design.md, Migration Plan): why the exchange refused the last stop sent anew, the
    // trailing stop the owner took away while the exchange holds it, and the mark of an order of a level to cancel. A stop of
    // the idea on the side of the profit from the price of the click never acted — the entry ignored it — and from now on it
    // would stand as one the owner set, so it is cleared on the trades still led.
    public override void Up()
    {
        Execute.Sql(
            """
            ALTER TABLE trades
                ADD COLUMN stop_refusal text NULL,
                DROP CONSTRAINT trades_trailing_state_check,
                ADD CONSTRAINT trades_trailing_state_check CHECK (trailing_state IN ('placed', 'refused', 'clearing'));

            ALTER TABLE trade_orders ADD COLUMN cancel_requested boolean NOT NULL DEFAULT false;

            UPDATE trades SET idea_stop = NULL
            WHERE state IN ('pending', 'open') AND idea_stop IS NOT NULL
              AND (click_price - idea_stop) * (CASE WHEN side = 'long' THEN 1 ELSE -1 END) <= 0;
            """);
    }

    public override void Down()
    {
        Execute.Sql(
            """
            ALTER TABLE trade_orders DROP COLUMN cancel_requested;

            UPDATE trades SET trailing_state = NULL WHERE trailing_state = 'clearing';
            ALTER TABLE trades
                DROP CONSTRAINT trades_trailing_state_check,
                ADD CONSTRAINT trades_trailing_state_check CHECK (trailing_state IN ('placed', 'refused')),
                DROP COLUMN stop_refusal;
            """);
    }
}
