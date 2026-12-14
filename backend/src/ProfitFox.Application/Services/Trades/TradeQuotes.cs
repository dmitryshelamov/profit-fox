using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Ports.Security;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Accounts;
using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Services.Trades;

/// <summary>
///     <see cref="ITradeQuotes" /> over the exchanges (change edit-share-trade-stop-and-end, design.md, decision 1): a trade on
///     Bybit reads <see cref="IExchangeMarket" />; a trade on a share reads the last price at <see cref="IShareBroker" /> by
///     the token of its account and the step from the terms of the share in the catalog.
/// </summary>
public sealed class TradeQuotes(IExchangeMarket market, IShareBroker broker, IExchangeAccountRepository accounts, ISecretProtector protector, IInstrumentCatalog catalog) : ITradeQuotes
{
    public async Task<decimal?> PriceAsync(Trade trade, CancellationToken cancellationToken)
    {
        decimal? price;
        if (trade.OnShare)
        {
            try
            {
                price = await SharePriceAsync(trade, cancellationToken);
            }
            catch (ExchangeException)
            {
                // Not answered, paused by the limiter, or the token refused: the price is not known.
                return null;
            }
        }
        else
        {
            try
            {
                price = await market.PriceAsync(trade.Symbol, cancellationToken);
            }
            catch (ExchangeUnavailableException)
            {
                return null;
            }
        }

        return price is { } known and > 0 ? known : null;
    }

    public async Task<decimal?> TickAsync(Trade trade, CancellationToken cancellationToken)
    {
        if (!trade.OnShare)
        {
            try
            {
                return (await market.RulesAsync(trade.Symbol, cancellationToken))?.TickSize ?? 0m;
            }
            catch (ExchangeUnavailableException)
            {
                return 0m;
            }
        }

        try
        {
            // The share by its uid at the broker; by its ticker when the catalog gave another uid.
            List<Instrument> shares = [.. (await catalog.Shares(cancellationToken)).Where(instrument => instrument.Share is not null)];
            decimal? step = (shares.FirstOrDefault(instrument => instrument.Share!.Uid == trade.InstrumentUid)
                             ?? shares.FirstOrDefault(instrument => instrument.Symbol == trade.Symbol))?.Share!.PriceStep;
            return step is > 0 ? step : null;
        }
        catch (HistoryUnavailableException)
        {
            return null;
        }
    }

    private async Task<decimal?> SharePriceAsync(Trade trade, CancellationToken cancellationToken)
    {
        if (trade is not { AccountId: { } id, InstrumentUid: { } uid } || await accounts.FindAsync(id, cancellationToken) is not { BrokerAccount: { } number })
        {
            return null;
        }

        ExchangeCredentials credentials;
        try
        {
            ProtectedSecret? secret = await accounts.SecretAsync(id, cancellationToken);
            if (secret is null)
            {
                return null;
            }

            credentials = ExchangeCredentials.TInvest(protector.Reveal(id, secret), number);
        }
        catch (SecretUnreadableException)
        {
            return null;
        }

        return await broker.LastPriceAsync(credentials, uid, cancellationToken);
    }
}
