using Bybit.Net.Clients;
using Bybit.Net.Objects.Options;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ProfitFox.Infrastructure.Clients.Bybit;

/// <summary>
///     The one client of the public socket of Bybit for the process (change take-idea-trades, design.md, decision 3; change
///     use-live-book-in-candidate-pilot, design.md, decision 1): the prices of the trades and the live pairs of the pilot of
///     candidates go over the connections the package shares. Made on first use; closing a subscription leaves it open. A lost
///     connection is tried again after <c>reconnect</c>, the five seconds of the package unless a test says less.
/// </summary>
internal sealed class BybitPublicSocket(BybitSettings settings, TimeSpan? reconnect = null) : IDisposable
{
    private readonly Lazy<BybitSocketClient> _client = new Lazy<BybitSocketClient>(() =>
    {
        var options = new BybitSocketOptions { Environment = settings.Environment() };
        if (reconnect is { } interval)
        {
            options.ReconnectInterval = interval;
        }

        return new BybitSocketClient(Options.Create(options), NullLoggerFactory.Instance);
    });

    public BybitSocketClient Client => _client.Value;

    public void Dispose()
    {
        if (_client.IsValueCreated)
        {
            _client.Value.Dispose();
        }
    }
}
