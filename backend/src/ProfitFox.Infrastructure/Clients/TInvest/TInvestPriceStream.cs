using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

using Tinkoff.InvestApi.V1;

namespace ProfitFox.Infrastructure.Clients.TInvest;

/// <summary>
///     The last prices of the shares of the open trades by <c>MarketDataServerSideStream</c> (change take-moex-idea-trades,
///     design.md, decision 11), opened by the token of the account the caller names at each opening: an account without trades
///     or with a token the broker refuses gives way to another one at the next opening. The tickers name the share by its
///     <c>uid</c>; a message without a price passes nothing. The loop, the ping of 30 seconds and the states are those of
///     <see cref="TInvestStreamLoop" />.
/// </summary>
internal sealed class TInvestPriceStream(TInvestClients clients, TInvestStreamLoop streams, ILogger? logger = null) : ISharePriceStream
{
    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    public Task<IExchangeSubscription> OpenAsync(
        Func<CancellationToken, Task<ExchangeCredentials?>> credentials,
        IReadOnlyCollection<string> uids,
        Action<ExchangeTicker> onTicker,
        Action<ExchangeStreamState> onState,
        CancellationToken cancellationToken)
    {
        string[] shares = [.. uids.Distinct()];
        if (shares.Length == 0)
        {
            // No share, nothing to subscribe to: the broker would refuse an empty subscription at each opening.
            return Task.FromResult<IExchangeSubscription>(new NoSubscription());
        }

        TInvestStreamReader prices = (account, opened, token) => streams.PumpAsync(
            account,
            TInvestGroup.MarketData,
            "MarketDataServerSideStream",
            options => clients.MarketDataStream.MarketDataServerSideStream(Request(shares), options),
            response => Tell(response, onTicker),
            opened,
            token);
        return Task.FromResult(streams.Start("prices", credentials, [prices], onState, cancellationToken));
    }

    /// <summary>
    ///     The request of the stream: the last prices of the shares, and the ping of 30 seconds.
    /// </summary>
    public static MarketDataServerSideStreamRequest Request(IEnumerable<string> uids)
    {
        var last = new SubscribeLastPriceRequest { SubscriptionAction = SubscriptionAction.Subscribe };
        last.Instruments.AddRange(uids.Select(uid => new LastPriceInstrument { InstrumentId = uid }));
        return new MarketDataServerSideStreamRequest
        {
            SubscribeLastPriceRequest = last,
            PingSettings = new PingDelaySettings { PingDelayMs = (int)TInvestStreamLoop.Ping.TotalMilliseconds }
        };
    }

    private void Tell(MarketDataResponse response, Action<ExchangeTicker> onTicker)
    {
        switch (response.PayloadCase)
        {
            case MarketDataResponse.PayloadOneofCase.SubscribeLastPriceResponse:
                IReadOnlyList<LastPriceSubscription> subscriptions = [.. response.SubscribeLastPriceResponse.LastPriceSubscriptions];
                if (subscriptions.Count > 0 && subscriptions.All(subscription => subscription.SubscriptionStatus != SubscriptionStatus.Success))
                {
                    throw new ExchangeException("Т-Инвест не открыл подписку на цены") { Exchange = Exchange.TInvest };
                }

                if (subscriptions.Any(subscription => subscription.SubscriptionStatus != SubscriptionStatus.Success))
                {
                    _logger.LogWarning("T-Invest took not every share into the stream of prices");
                }

                break;
            case MarketDataResponse.PayloadOneofCase.LastPrice:
                decimal price = TInvestUnits.Of(response.LastPrice.Price);
                if (price > 0m && response.LastPrice.InstrumentUid.Length > 0)
                {
                    onTicker(new ExchangeTicker(response.LastPrice.InstrumentUid, null, price));
                }

                break;
        }
    }

    private sealed class NoSubscription : IExchangeSubscription
    {
        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }
}
