using ProfitFox.Domain.ValueObjects.Ideas;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Domain.Repositories;

/// <summary>
///     Where it is kept whether each strategy gives ideas (change add-ideas-and-market, design.md, decision 6); the record goes
///     with its strategy.
/// </summary>
public interface IStrategyIdeasRepository
{
    /// <summary>
    ///     The record of the strategy on <paramref name="exchange" /> (change add-moex-ideas, design.md, decision 1).
    /// </summary>
    Task<StrategyIdeas?> FindAsync(Guid strategyId, CancellationToken cancellationToken, Exchange exchange = Exchange.Bybit);

    /// <summary>
    ///     Writes the record of the strategy on its exchange, replacing the one it had there.
    /// </summary>
    Task SetAsync(StrategyIdeas ideas, CancellationToken cancellationToken);

    /// <summary>
    ///     The records of every strategy that has one, of both exchanges.
    /// </summary>
    Task<IReadOnlyList<StrategyIdeas>> AllAsync(CancellationToken cancellationToken);
}
