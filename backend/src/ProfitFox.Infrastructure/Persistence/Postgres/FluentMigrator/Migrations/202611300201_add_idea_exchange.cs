using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202611300201)]
public sealed class AddIdeaExchangeMigration : Migration
{
    // Change add-moex-ideas (design.md, decisions 1, 3 and 7): the inclusion of ideas is a row per strategy and exchange, the
    // rows of before are those of Bybit; an idea carries its exchange and currency, the end of its time is stored — empty for
    // an idea of a share while the schedule does not reach it — and the outcome of an idea of a share is in roubles.
    public override void Up()
    {
        Execute.Sql(
            """
            ALTER TABLE strategy_ideas
                ADD COLUMN exchange text NOT NULL DEFAULT 'bybit',
                DROP CONSTRAINT strategy_ideas_pk,
                ADD CONSTRAINT strategy_ideas_pk PRIMARY KEY (strategy_id, exchange),
                ADD CONSTRAINT strategy_ideas_exchange_ck CHECK (exchange IN ('bybit', 'tinvest'));

            ALTER TABLE ideas
                ADD COLUMN exchange text NOT NULL DEFAULT 'bybit',
                ADD COLUMN currency text NOT NULL DEFAULT 'USDT',
                ADD COLUMN result_rub double precision NULL,
                ALTER COLUMN until DROP NOT NULL,
                ADD CONSTRAINT ideas_exchange_ck CHECK (exchange IN ('bybit', 'tinvest')),
                ADD CONSTRAINT ideas_currency_ck CHECK (currency IN ('USDT', 'RUB'));

            UPDATE ideas SET until = moment + make_interval(mins => after_minutes) WHERE until IS NULL;
            """);
    }

    public override void Down()
    {
        Execute.Sql(
            """
            DELETE FROM ideas WHERE exchange <> 'bybit';
            DELETE FROM strategy_ideas WHERE exchange <> 'bybit';
            ALTER TABLE ideas
                DROP CONSTRAINT ideas_currency_ck,
                DROP CONSTRAINT ideas_exchange_ck,
                DROP COLUMN result_rub,
                DROP COLUMN currency,
                DROP COLUMN exchange;
            UPDATE ideas SET until = moment + make_interval(mins => after_minutes) WHERE until IS NULL;
            ALTER TABLE ideas ALTER COLUMN until SET NOT NULL;

            ALTER TABLE strategy_ideas
                DROP CONSTRAINT strategy_ideas_exchange_ck,
                DROP CONSTRAINT strategy_ideas_pk,
                DROP COLUMN exchange,
                ADD CONSTRAINT strategy_ideas_pk PRIMARY KEY (strategy_id);
            """);
    }
}
