using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202611290002)]
public sealed class AddTradeProfitPlanMigration : Migration
{
    // The plan of the protection of the profit of a trade and its state (change add-profit-protection, design.md, decisions 2,
    // 4, 5 and 6): the plan it got at the click — empty columns for a trade written before or led without it —, the stop of
    // the breakeven and when the exchange took it, the trailing stop and why it was refused; an order of a level is a limit
    // order with its price and the number of its level.
    public override void Up()
    {
        Execute.Sql(
            """
            ALTER TABLE trades
                ADD COLUMN breakeven_trigger numeric NULL,
                ADD COLUMN profit_levels jsonb NULL,
                ADD COLUMN trailing_trigger numeric NULL,
                ADD COLUMN trailing_distance numeric NULL,
                ADD COLUMN breakeven_stop numeric NULL,
                ADD COLUMN breakeven_at timestamptz NULL,
                ADD COLUMN trailing_state text NULL CHECK (trailing_state IN ('placed', 'refused')),
                ADD COLUMN trailing_refusal text NULL;

            ALTER TABLE trade_orders
                ADD COLUMN price numeric NULL,
                ADD COLUMN level integer NULL,
                DROP CONSTRAINT trade_orders_purpose_check,
                ADD CONSTRAINT trade_orders_purpose_check CHECK (purpose IN ('entry', 'close', 'milestone'));
            CREATE INDEX trade_orders_milestones_ix ON trade_orders (trade_id) WHERE purpose = 'milestone' AND status IN ('pending', 'sent');
            """);
    }

    public override void Down()
    {
        Execute.Sql(
            """
            DROP INDEX trade_orders_milestones_ix;
            DELETE FROM trade_orders WHERE purpose = 'milestone';
            ALTER TABLE trade_orders
                DROP CONSTRAINT trade_orders_purpose_check,
                ADD CONSTRAINT trade_orders_purpose_check CHECK (purpose IN ('entry', 'close')),
                DROP COLUMN level,
                DROP COLUMN price;

            ALTER TABLE trades
                DROP COLUMN trailing_refusal,
                DROP COLUMN trailing_state,
                DROP COLUMN breakeven_at,
                DROP COLUMN breakeven_stop,
                DROP COLUMN trailing_distance,
                DROP COLUMN trailing_trigger,
                DROP COLUMN profit_levels,
                DROP COLUMN breakeven_trigger;
            """);
    }
}
