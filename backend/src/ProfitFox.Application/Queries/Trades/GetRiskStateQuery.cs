using MediatR;

using ProfitFox.Application.Contracts.Trades;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Queries.Trades;

/// <summary>
///     The state of the risk module from the base (change take-idea-trades, design.md, decisions 11 and 13): the loss of the
///     day by the outcomes closed since its start and the results of the open trades the trading Worker wrote, the counters
///     against the limits, the emergency stop, the trading Worker and how the accounts are read. Bybit is not called.
/// </summary>
public sealed record GetRiskStateQuery(Exchange Exchange = Exchange.Bybit) : IRequest<RiskStateInternal>;

internal sealed class GetRiskStateQueryHandler(
    ITradeSettingsRepository settings,
    ITradeRepository trades,
    ITradeHaltRepository halt,
    ITraderLeaseRepository trader,
    IExchangeAccountRepository accounts,
    TInvestTrading switches,
    ITradingCalendarProvider calendars,
    TimeProvider time) : IRequestHandler<GetRiskStateQuery, RiskStateInternal>
{
    public async Task<RiskStateInternal> Handle(GetRiskStateQuery request, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        Exchange exchange = request.Exchange;
        TradeSettings risk = await settings.GetAsync(exchange, cancellationToken);
        TradeHalt ban = await halt.GetAsync(exchange, cancellationToken);
        (IReadOnlyList<(DateTimeOffset ClosedAt, decimal Result)> closed, IReadOnlyList<decimal> open) = await trades.DayAsync(exchange, DayLoss.Start(now, ban.LiftedAt, exchange), cancellationToken);
        (int count, decimal amount, _) = await trades.CountersAsync(exchange, null, "", cancellationToken);
        IReadOnlyList<TradeBook> holding = await trades.HoldingAsync(exchange, cancellationToken);
        TraderState? lease = await trader.StateAsync(cancellationToken);
        IReadOnlyList<ExchangeAccount> all = await accounts.AllAsync(cancellationToken);
        (bool? sessionOpen, DateTimeOffset? opens) = exchange == Exchange.TInvest ? await SessionAsync(now, cancellationToken) : (null, null);
        return new RiskStateInternal(
            risk,
            TradeSettingsRules.Missing(risk, exchange),
            DayLoss.Count(closed, open, now, ban.LiftedAt, exchange),
            count,
            amount,
            ban,
            ban.Halted ? [.. holding.Where(book => book.Trade.State == TradeState.Error).Select(book => book.Trade.Symbol)] : [],
            lease?.Alive ?? false,
            lease?.Alive == true ? lease.Worker : null,
            // Every account: «no account at all» against «no account of Bybit». The stream and the poll are of the accounts of
            // the exchange of the state (second round of the review, finding 8).
            all.Count,
            all.Count(account => account.Exchange == exchange && account.Feed == "stream"),
            [.. all.Where(account => account.Exchange == exchange && account.Feed == "poll").Select(account => new PolledAccountInternal(account.Id, account.Name, account.FeedChangedAt ?? now))],
            all.Count(account => account.Exchange == Exchange.Bybit))
        {
            Exchange = exchange,
            ExchangeAccounts = all.Count(account => account.Exchange == exchange),
            TradingEnabled = exchange == Exchange.Bybit || switches.Enabled,
            ShortsEnabled = exchange == Exchange.Bybit || switches.ShortsOn,
            SessionOpen = sessionOpen,
            Opens = opens
        };
    }

    // The main session by the calendar of the bench; not known while the calendar does not read.
    private async Task<(bool?, DateTimeOffset?)> SessionAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            TradingCalendar calendar = await calendars.Get(Exchange.TInvest, cancellationToken);
            (bool open, DateTimeOffset? next) = ShareTrader.Session(calendar, now);
            return (open, next);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return (null, null);
        }
    }
}
