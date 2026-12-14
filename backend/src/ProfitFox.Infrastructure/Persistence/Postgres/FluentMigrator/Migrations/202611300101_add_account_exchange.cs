using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202611300101)]
public sealed class AddAccountExchangeMigration : Migration
{
    // The exchange of an account (change add-tinvest-accounts, design.md, decision 1): bybit for every account of before; an
    // account of tinvest has its account at the broker, the name of that account and the tariff of the owner, and neither a
    // UID nor an API key. The row is checked by its exchange, and an account at the broker is one of its kind. The token of
    // T-Invest lives in the columns of the secret. Down stops on an account of tinvest: it has no UID and no key to keep.
    public override void Up()
    {
        Execute.Sql(
            """
            ALTER TABLE exchange_accounts
                ADD COLUMN exchange text NOT NULL DEFAULT 'bybit' CONSTRAINT exchange_accounts_exchange_check CHECK (exchange IN ('bybit', 'tinvest')),
                ADD COLUMN broker_account text NULL,
                ADD COLUMN broker_account_name text NULL,
                ADD COLUMN tariff text NULL,
                ALTER COLUMN uid DROP NOT NULL,
                ALTER COLUMN api_key DROP NOT NULL,
                ADD CONSTRAINT exchange_accounts_fields_check CHECK (
                    (exchange = 'bybit' AND uid IS NOT NULL AND api_key IS NOT NULL)
                    OR (exchange = 'tinvest' AND broker_account IS NOT NULL));
            CREATE UNIQUE INDEX exchange_accounts_broker_account_ux ON exchange_accounts (broker_account) WHERE broker_account IS NOT NULL;
            """);
    }

    public override void Down()
    {
        Execute.Sql(
            """
            DROP INDEX exchange_accounts_broker_account_ux;
            ALTER TABLE exchange_accounts
                DROP CONSTRAINT exchange_accounts_fields_check,
                ALTER COLUMN api_key SET NOT NULL,
                ALTER COLUMN uid SET NOT NULL,
                DROP COLUMN tariff,
                DROP COLUMN broker_account_name,
                DROP COLUMN broker_account,
                DROP COLUMN exchange;
            """);
    }
}
