using MediatR;

using Microsoft.Extensions.Logging;

using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Ports.Security;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Repositories;

namespace ProfitFox.Application.Commands.Trades.RunTrader;

/// <summary>
///     Leads the trades while the lease holds: the trades of Bybit and the trades on the shares at T-Invest, each exchange in
///     its own loop (change take-moex-idea-trades, design.md, decision 15), so a call of one exchange that waits for its
///     deadline never holds the other. When one loop ends — the lease is lost, the Worker stops — the other is stopped too.
/// </summary>
public sealed record RunTraderCommand(string Worker) : IRequest<bool>;

internal sealed class RunTraderCommandHandler(
    ITradeRepository trades,
    ITradeHaltRepository halt,
    ITradeSettingsRepository settings,
    IExchangeAccountRepository accounts,
    IExchangeTrading trading,
    IExchangeMarket market,
    IExchangeStream streams,
    IExchangePriceStream prices,
    IShareBroker broker,
    IShareBrokerStream shareStreams,
    ISharePriceStream sharePrices,
    ITradingCalendarProvider calendars,
    ISecretProtector protector,
    TradingSettings options,
    TInvestTrading switches,
    TimeProvider time,
    ILogger<Trader> logger,
    ILogger<ShareTrader> shareLogger) : IRequestHandler<RunTraderCommand, bool>
{
    public async Task<bool> Handle(RunTraderCommand request, CancellationToken cancellationToken)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var trader = new Trader(trades, halt, settings, accounts, trading, market, streams, prices, protector, options, time, logger);
        var shares = new ShareTrader(trades, halt, settings, accounts, broker, shareStreams, sharePrices, calendars, protector, options, switches, time, shareLogger);
        var bybit = Task.Run(() => trader.RunAsync(request.Worker, both.Token), CancellationToken.None);
        var tinvest = Task.Run(() => shares.RunAsync(request.Worker, both.Token), CancellationToken.None);
        await Task.WhenAny(bybit, tinvest);
        await both.CancelAsync();
        try
        {
            await Task.WhenAll(bybit, tinvest);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !bybit.IsFaulted && !tinvest.IsFaulted)
        {
            // The other loop stopped because the first one ended.
        }

        // A lost lease of either loop goes up as it is; the loops end only on it or on the stop.
        foreach (Task loop in new[] { bybit, tinvest }.Where(loop => loop.IsFaulted))
        {
            await loop;
        }

        return true;
    }
}
