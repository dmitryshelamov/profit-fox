using Grpc.Net.Client;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.ValueObjects.Accounts;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Infrastructure.Clients.TInvest;

internal static class TInvestRegistrar
{
    /// <summary>
    ///     The reader of T-Invest (change add-tinvest-accounts, design.md, decision 5): the settings <c>TInvest</c>, checked
    ///     against the rule of the address — strictly, as outside development, until <see cref="RequireAtStart" /> tells the
    ///     environment —, the roots of the file next to the application, one channel for the process to
    ///     <c>TInvest:Endpoint</c> and the client on it. A handler takes the reader as <see cref="Lazy{T}" />, so it is built
    ///     only for a call of T-Invest and nothing of Bybit depends on it. A test host replaces the roots or the port by
    ///     registering its own afterwards.
    /// </summary>
    public static void Configure(IConfiguration configuration, IServiceCollection services)
    {
        services.TryAddSingleton(new TInvestEndpointPolicy(Development: false));
        services.AddOptions<TInvestSettings>().Bind(configuration.GetSection("TInvest"));
        services.AddSingleton<IValidateOptions<TInvestSettings>, TInvestSettingsValidator>();
        services.TryAddSingleton(new TInvestRootFile(TInvestCertificates.RootFile));
        services.TryAddSingleton(new TInvestRootPolicy(UnreadableStopsStart: true));
        services.AddSingleton(provider => TInvestCertificates.FromFile(provider.GetRequiredService<TInvestRootFile>().Path));
        services.AddSingleton(provider => TInvestChannel.Open(
            provider.GetRequiredService<IOptions<TInvestSettings>>().Value,
            provider.GetRequiredService<TInvestCertificates>()));
        services.AddSingleton(Reader);
        services.AddTransient(provider => new Lazy<ITInvestAccountReader>(provider.GetRequiredService<ITInvestAccountReader>));
    }

    /// <summary>
    ///     The reader of T-Invest of the process: the client over the channel. In a host that starts with a root file that
    ///     does not read (<see cref="TInvestRootPolicy" /> — the Worker) there is no channel, and the reader answers every
    ///     call as a broker that is unavailable.
    /// </summary>
    /// <exception cref="TInvestRootUnreadableException">The root file does not read, and the host is one it stops.</exception>
    public static ITInvestAccountReader Reader(IServiceProvider provider)
    {
        try
        {
            return new TInvestAccountClient(
                provider.GetRequiredService<TInvestChannel>(),
                provider.GetRequiredService<IOptions<TInvestSettings>>().Value,
                provider.GetService<ILogger<TInvestAccountClient>>());
        }
        catch (TInvestRootUnreadableException exception) when (!provider.GetRequiredService<TInvestRootPolicy>().UnreadableStopsStart)
        {
            return new TInvestWithoutRoot(exception.File);
        }
    }

    /// <summary>
    ///     The check of the settings <c>TInvest</c> when the host starts, in the environment of the host: a refused address
    ///     stops the start, and the message names the setting. A root file that is there and does not read stops the start
    ///     too when <paramref name="unreadableRootStopsStart" /> — the API —, and otherwise — the Worker, which must lead the
    ///     trades of Bybit whatever happens to T-Invest — gives one error and leaves T-Invest unavailable; an absent file
    ///     gives one warning (<see cref="TInvestRootCheck" />).
    /// </summary>
    public static void RequireAtStart(IServiceCollection services, bool development, bool unreadableRootStopsStart)
    {
        services.Replace(ServiceDescriptor.Singleton(new TInvestEndpointPolicy(development)));
        services.Replace(ServiceDescriptor.Singleton(new TInvestRootPolicy(unreadableRootStopsStart)));
        services.AddOptions<TInvestSettings>().ValidateOnStart();
        services.AddHostedService<TInvestRootCheck>();
    }
}

/// <summary>
///     Where the root «Russian Trusted Root CA» of the channel to T-Invest is read from: <see cref="TInvestCertificates.RootFile" />
///     next to the application; a test host gives another file.
/// </summary>
internal sealed record TInvestRootFile(string Path);

/// <summary>
///     Whether a root file of T-Invest that is there and does not read stops the start of the host (third round of the
///     review, finding 3): it stops the API, where the owner adds an account and sees the message at once, and does not stop
///     the Worker, which calls no T-Invest in this change and leads the open trades of Bybit. The change with the trades in
///     roubles has to look at this again: its Worker needs the channel.
/// </summary>
internal sealed record TInvestRootPolicy(bool UnreadableStopsStart);

/// <summary>
///     The root file of T-Invest when the host starts (second round of the review, finding 1): read, its root is what the
///     channel trusts besides the system store; there and unreadable — empty, of another format, not allowed to read —, the
///     host does not start, and the message names the file — or, in a host <see cref="TInvestRootPolicy" /> lets go on, the
///     journal gets one error that names the file, and T-Invest is unavailable there; absent, the host starts with one
///     warning, as T-Invest is then reachable only if the system store trusts its chain.
/// </summary>
internal sealed class TInvestRootCheck(TInvestRootFile root, TInvestRootPolicy policy, ILogger<TInvestRootCheck> logger) : IHostedService
{
    /// <exception cref="TInvestRootUnreadableException">The root file is there and does not read, and the host is one it stops.</exception>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (TInvestCertificates.ReadRoot(root.Path) is { } read)
            {
                read.Dispose();
            }
            else
            {
                logger.LogWarning("The root certificate of T-Invest {File} is absent: T-Invest is reachable only if the system store trusts the chain of its certificate", root.Path);
            }
        }
        catch (TInvestRootUnreadableException exception) when (!policy.UnreadableStopsStart)
        {
            // The text of the exception names the file and what to do with it.
            logger.LogError("{Problem} The Worker goes on without T-Invest: every call of T-Invest is answered as unavailable until the file reads and the Worker is started anew", exception.Message);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}

/// <summary>
///     The reader of T-Invest of a host that started with a root file that does not read (third round of the review, finding
///     3): there is no channel, and every call is answered as a broker that is unavailable, naming the file. It writes
///     nothing to the journal: the start of the host told the file once.
/// </summary>
internal sealed class TInvestWithoutRoot(string file) : ITInvestAccountReader
{
    public Task<IReadOnlyList<BrokerAccountInfo>> AccountsAsync(string token, CancellationToken cancellationToken)
    {
        return Task.FromException<IReadOnlyList<BrokerAccountInfo>>(Unavailable());
    }

    public Task<MarginTrading> MarginAsync(string token, string brokerAccount, CancellationToken cancellationToken)
    {
        return Task.FromException<MarginTrading>(Unavailable());
    }

    public Task<TInvestFree> FreeAsync(string token, string brokerAccount, CancellationToken cancellationToken)
    {
        return Task.FromException<TInvestFree>(Unavailable());
    }

    public Task<string?> TariffAsync(string token, CancellationToken cancellationToken)
    {
        return Task.FromException<string?>(Unavailable());
    }

    private ExchangeUnavailableException Unavailable()
    {
        return new ExchangeUnavailableException($"T-Invest is unavailable: the root certificate {file} does not read") { Exchange = Exchange.TInvest };
    }
}

/// <summary>
///     Whether the process runs in development, where the address of T-Invest may also be one of this machine.
/// </summary>
internal sealed record TInvestEndpointPolicy(bool Development);

/// <summary>
///     The rule of <see cref="TInvestSettings.Problem" /> for the options: the settings are read only through it.
/// </summary>
internal sealed class TInvestSettingsValidator(TInvestEndpointPolicy policy) : IValidateOptions<TInvestSettings>
{
    public ValidateOptionsResult Validate(string? name, TInvestSettings options)
    {
        return options.Problem(policy.Development) is { } problem ? ValidateOptionsResult.Fail(problem) : ValidateOptionsResult.Success;
    }
}

/// <summary>
///     The one channel of the process to T-Invest: HTTP/2 over TLS to <c>TInvest:Endpoint</c>, with the trust of
///     <see cref="TInvestCertificates" />. A call the bench itself cancels is an <see cref="OperationCanceledException" />, not a
///     refusal of the broker. The channel has no journal: its records could carry the headers of a call.
/// </summary>
/// <remarks>
///     A certificate <see cref="TInvestCertificates.Accepts" /> does not take ends the handshake with
///     <see cref="TInvestCertificateRejectedException" />, thrown by the validation itself: the mark travels within the failure
///     of that very connection to the call that waited for it, so calls that go at once share nothing. A field of the channel
///     would be one for all its calls, and the connection is opened outside the context of the call that asked for it.
/// </remarks>
internal sealed class TInvestChannel(GrpcChannel channel) : IDisposable
{
    public GrpcChannel Channel { get; } = channel;

    public static TInvestChannel Open(TInvestSettings settings, TInvestCertificates certificates)
    {
        var handler = new SocketsHttpHandler
        {
            EnableMultipleHttp2Connections = true,
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
            ConnectTimeout = settings.CallTimeout,
            SslOptions =
            {
                RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
                    certificates.Accepts(certificate, chain, errors) ? true : throw new TInvestCertificateRejectedException(errors, chain)
            }
        };
        return new TInvestChannel(GrpcChannel.ForAddress(
            settings.Endpoint,
            new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true, ThrowOperationCanceledOnCancellation = true }));
    }

    public void Dispose()
    {
        Channel.Dispose();
    }
}
