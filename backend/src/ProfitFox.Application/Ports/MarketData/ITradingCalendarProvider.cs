using ProfitFox.Domain.ValueObjects.MarketData;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Application.Ports.MarketData;

/// <summary>
///     The trading time of an exchange (change add-moex-shares, design.md, decision 3): <see cref="TradingCalendar.Always" />
///     for Bybit; for T-Invest the days of the schedule of the market-data service from the start of the history of shares to
///     the last day the service knows, read again at least once an hour. One calendar for an exchange, not for a share. A run
///     takes it once at its start and counts on it to the end.
/// </summary>
public interface ITradingCalendarProvider
{
    /// <exception cref="Exceptions.HistoryUnavailableException">The schedule was never read and the service did not answer.</exception>
    ValueTask<TradingCalendar> Get(MarketExchange exchange, CancellationToken cancellation);
}
