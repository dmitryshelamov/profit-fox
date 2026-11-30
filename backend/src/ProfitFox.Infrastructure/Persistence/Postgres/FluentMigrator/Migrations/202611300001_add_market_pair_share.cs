using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202611300001)]
public sealed class AddMarketPairShareMigration : Migration
{
    // The shares of T-Invest in the snapshot (change add-moex-shares, design.md, decision 2): the exchange and the currency
    // of a row, bybit and USDT for the rows already there, and the terms of a share — its uid, the name of the company, the
    // lot, the step of the price and whether a short is allowed — empty for a pair; the kind moex.
    public override void Up()
    {
        Execute.Sql(
            """
            ALTER TABLE market_pairs
                ADD COLUMN exchange text NOT NULL DEFAULT 'bybit',
                ADD COLUMN currency text NOT NULL DEFAULT 'USDT',
                ADD COLUMN uid text NULL,
                ADD COLUMN name text NULL,
                ADD COLUMN lot numeric NULL,
                ADD COLUMN price_step numeric NULL,
                ADD COLUMN short_enabled boolean NULL,
                ADD CONSTRAINT market_pairs_exchange_ck CHECK (exchange IN ('bybit', 'tinvest')),
                DROP CONSTRAINT market_pairs_kind_ck,
                ADD CONSTRAINT market_pairs_kind_ck CHECK (kind IN ('crypto', 'stock', 'moex'));
            """);
    }

    public override void Down()
    {
        Execute.Sql(
            """
            DELETE FROM market_pairs WHERE kind = 'moex';
            ALTER TABLE market_pairs
                DROP CONSTRAINT market_pairs_kind_ck,
                ADD CONSTRAINT market_pairs_kind_ck CHECK (kind IN ('crypto', 'stock')),
                DROP CONSTRAINT market_pairs_exchange_ck,
                DROP COLUMN short_enabled,
                DROP COLUMN price_step,
                DROP COLUMN lot,
                DROP COLUMN name,
                DROP COLUMN uid,
                DROP COLUMN currency,
                DROP COLUMN exchange;
            """);
    }
}
