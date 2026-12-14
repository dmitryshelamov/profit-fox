using Bybit.Net.Objects.Models.V5;

using CryptoExchange.Net.Objects;
using CryptoExchange.Net.Objects.Sockets;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;

namespace ProfitFox.Infrastructure.Clients.Bybit;

/// <summary>
///     The public stream of the prices on the <see cref="BybitPublicSocket" /> of the process (change take-idea-trades,
///     design.md, decision 3): <c>tickers.{pair}</c> of the linear category, the mark price and the last price (change
///     add-profit-protection, design.md, decision 4). One client for the process, so every pair of the Worker goes over the
///     connections the package shares; a subscription closes only its pair. Bybit sends the changed fields only: a price a message does not carry is null, and a
///     message with neither passes nothing.
/// </summary>
internal sealed class BybitPriceStream(BybitPublicSocket socket, ILogger<BybitPriceStream>? logger = null) : IExchangePriceStream
{
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    /// <summary>
    ///     The prices of a message of <c>tickers</c>; null when it carries neither.
    /// </summary>
    public static ExchangeTicker? Ticker(BybitLinearTickerUpdate update)
    {
        decimal? mark = update.MarkPrice is > 0 ? update.MarkPrice : null;
        decimal? last = update.LastPrice is > 0 ? update.LastPrice : null;
        return mark is null && last is null ? null : new ExchangeTicker(update.Symbol, mark, last);
    }

    public async Task<IExchangeSubscription> OpenAsync(string symbol, Action<ExchangeTicker> onTicker, Action<ExchangeStreamState> onState, CancellationToken cancellationToken)
    {
        WebSocketResult<UpdateSubscription> result = await socket.Client.V5LinearApi.SubscribeToTickerUpdatesAsync(
            symbol,
            update =>
            {
                if (Ticker(update.Data) is { } ticker)
                {
                    onTicker(ticker);
                }
            },
            cancellationToken);
        if (!result.Success)
        {
            _logger.LogWarning("Bybit refused the subscription of the prices of {Symbol}: {Code}, {Reason}", symbol, result.Error?.ErrorCode, result.Error?.Message);
            throw new ExchangeException($"Bybit не открыл поток цен {symbol}: {result.Error?.Message}");
        }

        var subscription = new BybitStreamSubscription(new Nothing(), onState);
        subscription.Add(result.Data!);
        return subscription;
    }

    // The client of the prices is the process's: closing a pair leaves it open.
    private sealed class Nothing : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
