using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Tests.Shared.Repositories;

/// <summary>
///     The calls the tests of Bybit made before the risk became a set per exchange (change take-moex-idea-trades, design.md,
///     decision 9): the same calls on the set, the ban and the trades of Bybit, so their expectations stay as they were.
/// </summary>
public static class BybitRisk
{
    public static Task<TradeSettings> GetAsync(this ITradeSettingsRepository settings, CancellationToken cancellationToken)
    {
        return settings.GetAsync(Exchange.Bybit, cancellationToken);
    }

    public static Task SaveAsync(this ITradeSettingsRepository settings, TradeSettings saved, CancellationToken cancellationToken)
    {
        return settings.SaveAsync(Exchange.Bybit, saved, cancellationToken);
    }

    public static Task<TradeHalt> GetAsync(this ITradeHaltRepository halt, CancellationToken cancellationToken)
    {
        return halt.GetAsync(Exchange.Bybit, cancellationToken);
    }

    public static Task<bool> HaltAsync(this ITradeHaltRepository halt, string worker, decimal loss, decimal limit, DateTimeOffset at, CancellationToken cancellationToken)
    {
        return halt.HaltAsync(Exchange.Bybit, worker, loss, limit, at, cancellationToken);
    }

    public static Task<bool> LiftAsync(this ITradeHaltRepository halt, DateTimeOffset at, CancellationToken cancellationToken)
    {
        return halt.LiftAsync(Exchange.Bybit, at, cancellationToken);
    }

    public static Task<(int Open, int Closed, decimal Result, decimal Fees, decimal Unrealised)> CountsAsync(this ITradeRepository trades, CancellationToken cancellationToken)
    {
        return trades.CountsAsync(Exchange.Bybit, cancellationToken);
    }

    public static Task<(IReadOnlyList<(DateTimeOffset ClosedAt, decimal Result)> Closed, IReadOnlyList<decimal> Open)> DayAsync(this ITradeRepository trades, DateTimeOffset from, CancellationToken cancellationToken)
    {
        return trades.DayAsync(Exchange.Bybit, from, cancellationToken);
    }

    public static Task<IReadOnlyList<TradeBook>> UnsettledAsync(this ITradeRepository trades, CancellationToken cancellationToken)
    {
        return trades.UnsettledAsync(Exchange.Bybit, cancellationToken);
    }
}
