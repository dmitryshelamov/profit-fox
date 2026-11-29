using Grpc.Net.Client;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using ProfitFox.Application.Ports.Exchange;

namespace ProfitFox.Infrastructure.Clients.TInvest;

internal static class TInvestRegistrar
{
    /// <summary>
    ///     The reader of T-Invest (change add-tinvest-accounts, design.md, decision 5): the settings <c>TInvest</c>, checked
    ///     against the rule of the address — strictly, as outside development, until <see cref="RequireAtStart" /> tells the
    ///     environment —, the roots of the file next to the application, one channel for the process to
    ///     <c>TInvest:Endpoint</c> and the client on it. A test host replaces the roots or the port by registering its own
    ///     afterwards.
    /// </summary>
    public static void Configure(IConfiguration configuration, IServiceCollection services)
    {
        services.TryAddSingleton(new TInvestEndpointPolicy(Development: false));
        services.AddOptions<TInvestSettings>().Bind(configuration.GetSection("TInvest"));
        services.AddSingleton<IValidateOptions<TInvestSettings>, TInvestSettingsValidator>();
        services.AddSingleton(_ => TInvestCertificates.FromFile(TInvestCertificates.RootFile));
        services.AddSingleton(provider => TInvestChannel.Open(
            provider.GetRequiredService<IOptions<TInvestSettings>>().Value,
            provider.GetRequiredService<TInvestCertificates>()));
        services.AddSingleton<ITInvestAccountReader>(provider => new TInvestAccountClient(
            provider.GetRequiredService<TInvestChannel>(),
            provider.GetRequiredService<IOptions<TInvestSettings>>().Value,
            provider.GetService<ILogger<TInvestAccountClient>>()));
    }

    /// <summary>
    ///     The check of the settings <c>TInvest</c> when the host starts, in the environment of the host: a refused address
    ///     stops the start, and the message names the setting.
    /// </summary>
    public static void RequireAtStart(IServiceCollection services, bool development)
    {
        services.Replace(ServiceDescriptor.Singleton(new TInvestEndpointPolicy(development)));
        services.AddOptions<TInvestSettings>().ValidateOnStart();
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
            SslOptions = { RemoteCertificateValidationCallback = (_, certificate, chain, errors) => certificates.Accepts(certificate, chain, errors) }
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
