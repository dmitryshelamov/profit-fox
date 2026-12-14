using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

using Tinkoff.InvestApi.V1;

namespace ProfitFox.Infrastructure.Clients.TInvest;

/// <summary>
///     The streams of an account of T-Invest on <c>OrderStateStream</c> and <c>PositionsStream</c> with its first snapshot
///     (change take-moex-idea-trades, design.md, decision 11): the orders, their fills in shares and the positions as the
///     messages the reads give, the ping of 30 seconds set at each call, the loop of <see cref="TInvestStreamLoop" /> that
///     opens them again with the token asked for anew. A message that cannot be told is not skipped silently: the caller is
///     told <see cref="ExchangeStreamState.Restored" /> and reads the account by a request. The messages go to the handler one
///     at a time; a handler that throws breaks the stream, which opens again.
/// </summary>
internal sealed class TInvestAccountStream(TInvestClients clients, TInvestStreamLoop streams, ILogger? logger = null) : IShareBrokerStream
{
    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    public Task<IExchangeSubscription> OpenAsync(
        Func<CancellationToken, Task<ExchangeCredentials?>> credentials,
        Action<ExchangeMessage> onMessage,
        Action<ExchangeStreamState> onState,
        CancellationToken cancellationToken)
    {
        var gate = new object();

        void Pass(Func<IReadOnlyList<ExchangeMessage>> tell)
        {
            IReadOnlyList<ExchangeMessage> messages;
            try
            {
                messages = tell();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogWarning("A message of the stream of T-Invest could not be told: {Reason}; the account is read by a request", TInvestStreamLoop.Describe(exception));
                lock (gate)
                {
                    onState(ExchangeStreamState.Restored);
                }

                return;
            }

            lock (gate)
            {
                foreach (ExchangeMessage message in messages)
                {
                    onMessage(message);
                }
            }
        }

        TInvestStreamReader orders = (account, opened, token) => streams.PumpAsync(
            account,
            TInvestGroup.Orders,
            "OrderStateStream",
            options => clients.OrdersStream.OrderStateStream(OrdersRequest(account), options),
            response => Orders(response, Pass),
            opened,
            token);
        TInvestStreamReader positions = (account, opened, token) => streams.PumpAsync(
            account,
            TInvestGroup.Operations,
            "PositionsStream",
            options => clients.OperationsStream.PositionsStream(PositionsRequest(account), options),
            response => Positions(response, Pass),
            opened,
            token);
        return Task.FromResult(streams.Start("account", credentials, [orders, positions], onState, cancellationToken));
    }

    /// <summary>
    ///     The request of <c>OrderStateStream</c>: the account, and the ping of 30 seconds — the default is 120.
    /// </summary>
    public static OrderStateStreamRequest OrdersRequest(ExchangeCredentials credentials)
    {
        var request = new OrderStateStreamRequest { PingDelayMillis = (int)TInvestStreamLoop.Ping.TotalMilliseconds };
        request.Accounts.Add(credentials.BrokerAccount ?? throw new ArgumentException("The credentials name no account of the broker.", nameof(credentials)));
        return request;
    }

    /// <summary>
    ///     The request of <c>PositionsStream</c>: the account, the first snapshot, and the ping of 30 seconds.
    /// </summary>
    public static PositionsStreamRequest PositionsRequest(ExchangeCredentials credentials)
    {
        var request = new PositionsStreamRequest
        {
            WithInitialPositions = true,
            PingSettings = new PingDelaySettings { PingDelayMs = (int)TInvestStreamLoop.Ping.TotalMilliseconds }
        };
        request.Accounts.Add(credentials.BrokerAccount ?? throw new ArgumentException("The credentials name no account of the broker.", nameof(credentials)));
        return request;
    }

    private static void Orders(OrderStateStreamResponse response, Action<Func<IReadOnlyList<ExchangeMessage>>> pass)
    {
        switch (response.PayloadCase)
        {
            case OrderStateStreamResponse.PayloadOneofCase.Subscription when response.Subscription.Status == ResultSubscriptionStatus.Error:
                throw new ExchangeException("Т-Инвест не открыл поток заявок") { Exchange = Exchange.TInvest };
            case OrderStateStreamResponse.PayloadOneofCase.OrderState:
                pass(() => TInvestMessages.Order(response.OrderState));
                break;
        }
    }

    private static void Positions(PositionsStreamResponse response, Action<Func<IReadOnlyList<ExchangeMessage>>> pass)
    {
        switch (response.PayloadCase)
        {
            case PositionsStreamResponse.PayloadOneofCase.Subscriptions when response.Subscriptions.Accounts.Any(account => account.SubscriptionStatus != PositionsAccountSubscriptionStatus.PositionsSubscriptionStatusSuccess):
                throw new ExchangeException("Т-Инвест не открыл поток позиций") { Exchange = Exchange.TInvest };
            case PositionsStreamResponse.PayloadOneofCase.Position:
                pass(() => [.. TInvestMessages.Positions(response.Position.Securities, true)]);
                break;
            case PositionsStreamResponse.PayloadOneofCase.InitialPositions:
                pass(() => [.. TInvestMessages.Positions(response.InitialPositions.Securities, true)]);
                break;
        }
    }
}
