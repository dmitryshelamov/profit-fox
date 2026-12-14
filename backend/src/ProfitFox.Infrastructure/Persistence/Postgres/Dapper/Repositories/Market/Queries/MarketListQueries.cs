namespace ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Market.Queries;

/// <summary>
///     The pieces of the statements of the list of the market; the columns and conditions come from
///     <see cref="Lists.ListColumns" />.
/// </summary>
internal static class MarketListQueries
{
    public const string Columns =
        """
        m.symbol AS "Symbol", m.price AS "Price", m.change_1h AS "Change1h", m.change_4h AS "Change4h", m.change_24h AS "Change24h",
        m.turnover_24h AS "Turnover24h", m.open_interest AS "OpenInterest", m.open_interest_usdt AS "OpenInterestUsdt", m.funding_rate AS "FundingRate",
        m.next_funding AS "NextFunding", m.updated_at AS "UpdatedAt", m.kind AS "Kind",
        m.exchange AS "ExchangeName", m.uid AS "Uid", m.name AS "Name", m.lot AS "Lot", m.price_step AS "PriceStep", m.short_enabled AS "ShortEnabled"
        """;

    // A part of the symbol, or of the name of a share (change add-moex-shares), whatever the case; the text is a value, not a
    // pattern. A pair has no name, so its search is the one it was.
    public const string Search = "(@Search IS NULL OR strpos(upper(m.symbol), upper(@Search)) > 0 OR strpos(upper(coalesce(m.name, '')), upper(@Search)) > 0)";

    // The open ideas of a pair that match the choices of an idea and the conditions of an idea.
    public static string OpenIdea(string conditions)
    {
        return $"""
                EXISTS (
                    SELECT 1 FROM ideas i LEFT JOIN strategies s ON s.id = i.strategy_id
                    WHERE i.symbol = m.symbol AND i.state = 'open'
                      AND (@Strategy IS NULL OR COALESCE(s.name, i.strategy_name) = @Strategy)
                      AND (@Timeframe IS NULL OR i.timeframe = @Timeframe)
                      AND {conditions})
                """;
    }

    // The last event of the pump of each pair of the page after the moment (change add-pump-events, design.md, decision 9).
    public const string Pumps =
        """
        SELECT DISTINCT ON (p.symbol) p.symbol AS "Symbol", p.moment AS "Moment", p.price AS "Price", p.rise AS "Rise"
        FROM pump_events p
        WHERE p.symbol = ANY(@Symbols) AND p.moment > @PumpSince
        ORDER BY p.symbol, p.moment DESC
        """;

    public const string Badges =
        """
        SELECT i.symbol AS "Symbol", COALESCE(s.name, i.strategy_name) AS "Strategy", i.timeframe AS "Timeframe", i.side AS "Side"
        FROM ideas i LEFT JOIN strategies s ON s.id = i.strategy_id
        WHERE i.state = 'open' AND i.symbol = ANY(@Symbols)
        ORDER BY i.moment DESC, i.id
        """;
}
