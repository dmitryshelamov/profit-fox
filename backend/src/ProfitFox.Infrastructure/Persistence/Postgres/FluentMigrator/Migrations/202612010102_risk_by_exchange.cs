using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202612010102)]
public sealed class RiskByExchangeMigration : Migration
{
    // Change take-moex-idea-trades (design.md, decision 9): the settings of the risk and the emergency stop are a row per
    // exchange — the row of before is the set and the ban of Bybit (id 1), T-Invest gets id 2. The set of T-Invest adds the
    // rate of the fee of the broker for the estimates.
    public override void Up()
    {
        Execute.Sql(
            """
            ALTER TABLE trade_settings
                DROP CONSTRAINT trade_settings_one_ck,
                ADD COLUMN exchange text NOT NULL DEFAULT 'bybit',
                ADD COLUMN fee_percent numeric NULL,
                ADD CONSTRAINT trade_settings_exchange_ck CHECK (id = 1 AND exchange = 'bybit' OR id = 2 AND exchange = 'tinvest');
            CREATE UNIQUE INDEX trade_settings_exchange_ux ON trade_settings (exchange);

            ALTER TABLE trade_halt
                DROP CONSTRAINT trade_halt_one_ck,
                ADD COLUMN exchange text NOT NULL DEFAULT 'bybit',
                ADD CONSTRAINT trade_halt_exchange_ck CHECK (id = 1 AND exchange = 'bybit' OR id = 2 AND exchange = 'tinvest');
            CREATE UNIQUE INDEX trade_halt_exchange_ux ON trade_halt (exchange);
            """);
    }

    public override void Down()
    {
        Execute.Sql(
            """
            DELETE FROM trade_halt WHERE id <> 1;
            DROP INDEX trade_halt_exchange_ux;
            ALTER TABLE trade_halt
                DROP CONSTRAINT trade_halt_exchange_ck,
                DROP COLUMN exchange,
                ADD CONSTRAINT trade_halt_one_ck CHECK (id = 1);

            DELETE FROM trade_settings WHERE id <> 1;
            DROP INDEX trade_settings_exchange_ux;
            ALTER TABLE trade_settings
                DROP CONSTRAINT trade_settings_exchange_ck,
                DROP COLUMN fee_percent,
                DROP COLUMN exchange,
                ADD CONSTRAINT trade_settings_one_ck CHECK (id = 1);
            """);
    }
}
