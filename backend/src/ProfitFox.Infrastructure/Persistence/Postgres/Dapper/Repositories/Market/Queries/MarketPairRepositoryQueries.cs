namespace ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Market.Queries;

/// <summary>
///     The statements on <c>market_pairs</c>, the snapshot of the market a row per pair.
/// </summary>
internal static class MarketPairRepositoryQueries
{
    // The whole snapshot in one statement: the pairs given are written, the others go. The windows of a pair come as text
    // and are cast to jsonb.
    public const string Replace =
        """
        WITH given AS (
            SELECT * FROM unnest(@Symbol, @Price, @Change1h, @Change4h, @Change24h, @Turnover24h, @OpenInterest, @OpenInterestUsdt, @FundingRate, @NextFunding, @UpdatedAt, @Kind,
                          @Exchange, @Currency, @Uid, @Name, @Lot, @PriceStep, @ShortEnabled, @Windows)
                AS g(symbol, price, change_1h, change_4h, change_24h, turnover_24h, open_interest, open_interest_usdt, funding_rate, next_funding, updated_at, kind,
                     exchange, currency, uid, name, lot, price_step, short_enabled, windows)
        ), gone AS (
            DELETE FROM market_pairs WHERE symbol NOT IN (SELECT symbol FROM given)
        )
        INSERT INTO market_pairs (symbol, price, change_1h, change_4h, change_24h, turnover_24h, open_interest, open_interest_usdt, funding_rate, next_funding, updated_at, kind,
                                  exchange, currency, uid, name, lot, price_step, short_enabled, windows)
        SELECT symbol, price, change_1h, change_4h, change_24h, turnover_24h, open_interest, open_interest_usdt, funding_rate, next_funding, updated_at, kind,
               exchange, currency, uid, name, lot, price_step, short_enabled, windows::jsonb
        FROM given
        ON CONFLICT (symbol) DO UPDATE SET
            price = EXCLUDED.price, change_1h = EXCLUDED.change_1h, change_4h = EXCLUDED.change_4h, change_24h = EXCLUDED.change_24h,
            turnover_24h = EXCLUDED.turnover_24h, open_interest = EXCLUDED.open_interest, open_interest_usdt = EXCLUDED.open_interest_usdt,
            funding_rate = EXCLUDED.funding_rate, next_funding = EXCLUDED.next_funding, updated_at = EXCLUDED.updated_at,
            kind = EXCLUDED.kind, exchange = EXCLUDED.exchange, currency = EXCLUDED.currency, uid = EXCLUDED.uid, name = EXCLUDED.name,
            lot = EXCLUDED.lot, price_step = EXCLUDED.price_step, short_enabled = EXCLUDED.short_enabled, windows = EXCLUDED.windows
        """;

    // The row of one pair: the columns of the list and its windows (change add-pair-window-stats, design.md, decision 5),
    // which the list does not read.
    public const string Find = $"SELECT {MarketListQueries.Columns}, m.windows::text AS \"Windows\" FROM market_pairs m WHERE m.symbol = @Symbol";
}
