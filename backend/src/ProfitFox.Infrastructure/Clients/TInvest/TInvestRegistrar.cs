using Grpc.Net.Client;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Services.Trades;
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
        services.TryAddSingleton<TInvestRootReport>();
        services.AddSingleton(provider => TInvestCertificates.FromFile(provider.GetRequiredService<TInvestRootFile>().Path));
        services.AddSingleton(provider => TInvestChannel.Open(
            provider.GetRequiredService<IOptions<TInvestSettings>>().Value,
            provider.GetRequiredService<TInvestCertificates>()));
        services.AddSingleton(Reader);
        ShareBroker(configuration, services);
        services.AddTransient(provider => new Lazy<ITInvestAccountReader>(provider.GetRequiredService<ITInvestAccountReader>));
    }

    /// <summary>
    ///     The broker of the trades on the shares (change take-moex-idea-trades, design.md, decisions 1, 11, 14, 15 and 19): the
    ///     limiter of the requests with the budgets <c>Trading:TInvest:Limits</c>, the metrics, the wrapper of the calls, the
    ///     broker and its two streams, one of each for the process. They share the channel of the reader, and a root file that
    ///     does not read leaves them answering as a broker that is unavailable.
    /// </summary>
    private static void ShareBroker(IConfiguration configuration, IServiceCollection services)
    {
        services.AddSingleton(configuration.GetSection("Trading:TInvest:Limits").Get<TInvestLimits>() ?? new TInvestLimits());
        services.AddSingleton(provider => new TInvestRequestGate(provider.GetRequiredService<TInvestLimits>(), provider.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddSingleton<TInvestMetrics>();
        services.AddSingleton(provider => new TInvestCall(
            provider.GetRequiredService<IOptions<TInvestSettings>>().Value,
            provider.GetRequiredService<TInvestRequestGate>(),
            provider.GetRequiredService<TInvestMetrics>(),
            provider.GetService<ILogger<TInvestCall>>()));
        services.AddSingleton(provider => new TInvestClients(() => provider.GetRequiredService<TInvestChannel>()));
        services.AddSingleton(provider => new TInvestStreamLoop(
            provider.GetRequiredService<TInvestCall>(),
            provider.GetRequiredService<TInvestRequestGate>(),
            provider.GetRequiredService<TInvestMetrics>(),
            provider.GetService<TimeProvider>() ?? TimeProvider.System,
            provider.GetService<ILogger<TInvestStreamLoop>>()));
        services.AddSingleton<IShareBroker>(provider => new TInvestShareBroker(
            provider.GetRequiredService<TInvestClients>(),
            provider.GetRequiredService<TInvestCall>(),
            provider.GetService<TInvestTrading>() ?? new TInvestTrading(),
            provider.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddSingleton<IShareBrokerStream>(provider => new TInvestAccountStream(
            provider.GetRequiredService<TInvestClients>(),
            provider.GetRequiredService<TInvestStreamLoop>(),
            provider.GetService<ILogger<TInvestAccountStream>>()));
        services.AddSingleton<ISharePriceStream>(provider => new TInvestPriceStream(
            provider.GetRequiredService<TInvestClients>(),
            provider.GetRequiredService<TInvestStreamLoop>(),
            provider.GetService<ILogger<TInvestPriceStream>>()));
    }

    /// <summary>
    ///     The reader of T-Invest of the process: the client over the channel. When the root file does not read as the reader
    ///     is built — in a host that started with such a file (<see cref="TInvestRootPolicy" /> — the Worker), or in any host
    ///     whose file read at its start and does not read at the first call of T-Invest (fourth round) — there is no channel,
    ///     and the reader answers every call as a broker that is unavailable, naming the file. The journal gets one error
    ///     about it: the one of the start, or else one here.
    /// </summary>
    public static ITInvestAccountReader Reader(IServiceProvider provider)
    {
        try
        {
            return new TInvestAccountClient(
                provider.GetRequiredService<TInvestChannel>(),
                provider.GetRequiredService<IOptions<TInvestSettings>>().Value,
                provider.GetService<ILogger<TInvestAccountClient>>());
        }
        catch (TInvestRootUnreadableException exception)
        {
            if (!provider.GetRequiredService<TInvestRootReport>().Unreadable)
            {
                // The text of the exception names the file and what to do with it.
                provider.GetService<ILogger<TInvestRootCheck>>()?.LogError(
                    "{Problem} T-Invest is unavailable: every call of T-Invest is answered as unavailable until the file reads and the host is started anew",
                    exception.Message);
            }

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
///     Whether the start of the host already told the journal that the root file does not read (fourth round), so that the
///     reader built later does not tell it again.
/// </summary>
internal sealed class TInvestRootReport
{
    public bool Unreadable { get; set; }
}

/// <summary>
///     The root file of T-Invest when the host starts (second round of the review, finding 1): read, its root is what the
///     channel trusts besides the system store; there and unreadable — empty, of another format, not allowed to read —, the
///     host does not start, and the message names the file — or, in a host <see cref="TInvestRootPolicy" /> lets go on, the
///     journal gets one error that names the file, and T-Invest is unavailable there; absent, the host starts with one
///     warning, as T-Invest is then reachable only if the system store trusts its chain.
/// </summary>
internal sealed class TInvestRootCheck(TInvestRootFile root, TInvestRootPolicy policy, TInvestRootReport report, ILogger<TInvestRootCheck> logger) : IHostedService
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
            report.Unreadable = true;
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}

/// <summary>
///     The reader of T-Invest of a host whose root file did not read when the reader was built (third round of the review,
///     finding 3; fourth round): there is no channel, and every call is answered as a broker that is unavailable, naming the
///     file — the API tells the owner the file in its answer. It writes nothing to the journal: the file was told once, at
///     the start of the host or when the reader was built.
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
        return new ExchangeUnavailableException($"T-Invest is unavailable: the root certificate {file} does not read")
        {
            Exchange = Exchange.TInvest,
            Detail = $"Т-Инвест недоступен: файл корневого сертификата {file} не читается. Положите туда корень «Russian Trusted Root CA» в формате .cer или уберите файл и перезапустите стенд."
        };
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
                    certificates.Rejection(certificate, chain, errors) is { } rejected ? throw rejected : true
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
