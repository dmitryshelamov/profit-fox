using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202612010001)]
public sealed class AddTradeExchangeMigration : Migration
{
    // Change take-moex-idea-trades (design.md, decisions 2, 5, 8): a trade knows its exchange, the uid, the lot and the
    // currency of a share, the rate of the fee of the broker at the click and the duration of its idea in trading time; the
    // trades before it are of Bybit. An order of a trade gets the key of the request at the broker and the kinds of the stop
    // orders; a fill knows whether its fee is an estimate. The charges of the broker for the carry are written once per
    // operation.
    public override void Up()
    {
        Execute.Sql(
            """
            ALTER TABLE trades
                ADD COLUMN exchange text NOT NULL DEFAULT 'bybit' CHECK (exchange IN ('bybit', 'tinvest')),
                ADD COLUMN instrument_uid text NULL,
                ADD COLUMN lot numeric NOT NULL DEFAULT 1,
                ADD COLUMN currency text NOT NULL DEFAULT 'USDT',
                ADD COLUMN fee_rate numeric NULL,
                ADD COLUMN idea_after_seconds bigint NULL;

            ALTER TABLE trade_orders
                ADD COLUMN request_id uuid NULL,
                DROP CONSTRAINT trade_orders_purpose_check,
                ADD CONSTRAINT trade_orders_purpose_check CHECK (purpose IN ('entry', 'close', 'milestone', 'stop', 'target'));

            ALTER TABLE trade_fills
                ADD COLUMN fee_state text NULL CHECK (fee_state IN ('estimated', 'unconfirmed'));

            CREATE TABLE trade_carry (
                operation_id text NOT NULL,
                account_id uuid NOT NULL,
                amount numeric NOT NULL,
                charged_at timestamptz NOT NULL,
                CONSTRAINT trade_carry_pk PRIMARY KEY (operation_id),
                CONSTRAINT trade_carry_once_ux UNIQUE (account_id, charged_at, amount)
            );
            """);
    }

    public override void Down()
    {
        Execute.Sql(
            """
            DROP TABLE trade_carry;

            ALTER TABLE trade_fills DROP COLUMN fee_state;

            DELETE FROM trade_orders WHERE purpose IN ('stop', 'target');
            ALTER TABLE trade_orders
                DROP CONSTRAINT trade_orders_purpose_check,
                ADD CONSTRAINT trade_orders_purpose_check CHECK (purpose IN ('entry', 'close', 'milestone')),
                DROP COLUMN request_id;

            ALTER TABLE trades
                DROP COLUMN idea_after_seconds,
                DROP COLUMN fee_rate,
                DROP COLUMN currency,
                DROP COLUMN lot,
                DROP COLUMN instrument_uid,
                DROP COLUMN exchange;
            """);
    }
}
