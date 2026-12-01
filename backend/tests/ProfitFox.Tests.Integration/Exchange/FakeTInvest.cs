using System.Net;
using System.Security.Cryptography.X509Certificates;

using Google.Protobuf;

using Grpc.Core;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Tinkoff.InvestApi.V1;

namespace ProfitFox.Tests.Integration.Exchange;

/// <summary>
///     T-Invest in the test process (change add-tinvest-accounts, design.md, decision 7): a gRPC server over TLS on a port of
///     this machine that answers <c>UsersService.GetAccounts</c>, <c>GetInfo</c>, <c>GetMarginAttributes</c> and
///     <c>OperationsService.GetPositions</c> with the answers it is given, refuses with a given status, the number of the
///     broker in <c>Status.Detail</c> and its text in the trailer <c>message</c>, as T-Invest does, or keeps silent; and
///     refuses <c>GetMarginAttributes</c> and <c>GetPositions</c> of an account <c>GetAccounts</c> does not name; answers a page of HTML with an HTTP status in place of gRPC; and records every call with its headers. The package of T-Invest has the clients only, so the services are bound here by
///     the names of the contract. Its certificate is that of <see cref="TestCertificates.Server" /> unless another is given.
///     Change take-moex-idea-trades, task 5.1: it also keeps the books of the broker — the orders per account with the
///     idempotency by <c>order_id</c>, the stop orders, the positions in shares with <c>balance</c> and <c>blocked</c>, the
///     operations —, answers the services of the orders, the stop orders, the market data and the operations, and serves the
///     three streams; where the behaviour of the broker is not known, it is a switch of this class (see
///     <c>FakeTInvest.Broker.cs</c>).
/// </summary>
public sealed partial class FakeTInvest : IAsyncDisposable
{
    /// <summary>
    ///     The text of the broker a refusal sends in its trailers; it must reach neither the journal nor an answer.
    /// </summary>
    public const string BrokerText = "broker-text-of-the-refusal";

    /// <summary>
    ///     The number of the broker for an account the token does not see.
    /// </summary>
    public const string UnknownAccount = "50002";

    private readonly Lock _gate = new Lock();
    private readonly Dictionary<string, Func<IMessage, ServerCallContext, Task<IMessage>>> _answers = new Dictionary<string, Func<IMessage, ServerCallContext, Task<IMessage>>>(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _pages = new Dictionary<string, int>(StringComparer.Ordinal);
    private HashSet<string> _known = new HashSet<string>(StringComparer.Ordinal);
    private WebApplication? _host;

    private FakeTInvest()
    {
        Accounts(Broker("2000123456", "Брокерский счёт"));
        Answer("GetInfo", new GetInfoResponse { Tariff = "investor" });
        Answer("GetMarginAttributes", new GetMarginAttributesResponse());
        Positions(0m);
        BrokerDefaults();
    }

    /// <summary>
    ///     <c>https://localhost:{port}</c>, the address of the settings <c>TInvest:Endpoint</c> of a test.
    /// </summary>
    public string Endpoint { get; private set; } = "";

    /// <summary>
    ///     Every call as its method, its headers, its request and its deadline — <see cref="DateTime.MaxValue" /> for none.
    /// </summary>
    public List<(string Method, IReadOnlyDictionary<string, string> Headers, IMessage Request, DateTime Deadline)> Calls { get; } = [];

    /// <summary>
    ///     The calls of the method.
    /// </summary>
    public IReadOnlyList<(string Method, IReadOnlyDictionary<string, string> Headers, IMessage Request, DateTime Deadline)> CallsOf(string method)
    {
        lock (_gate)
        {
            return [.. Calls.Where(call => call.Method == method)];
        }
    }

    public static async Task<FakeTInvest> Start(X509Certificate2? certificate = null, X509Certificate2Collection? chain = null)
    {
        var fake = new FakeTInvest();
        TestCertificates certificates = TestCertificates.Instance;
        X509Certificate2 server = certificate ?? certificates.Server;
        X509Certificate2Collection sent = chain ?? (certificate is null ? [certificates.Intermediate] : []);
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen =>
        {
            listen.Protocols = HttpProtocols.Http2;
            listen.UseHttps(new Microsoft.AspNetCore.Server.Kestrel.Https.HttpsConnectionAdapterOptions { ServerCertificate = server, ServerCertificateChain = sent });
        }));
        builder.Services.AddGrpc();
        builder.Services.AddSingleton(fake);
        WebApplication host = builder.Build();
        host.Use(fake.Page);
        host.MapGrpcService<FakeUsersService>();
        host.MapGrpcService<FakeOperationsService>();
        host.MapGrpcService<FakeOrdersService>();
        host.MapGrpcService<FakeStopOrdersService>();
        host.MapGrpcService<FakeMarketDataService>();
        host.MapGrpcService<FakeOrdersStreamService>();
        host.MapGrpcService<FakeOperationsStreamService>();
        host.MapGrpcService<FakeMarketDataStreamService>();
        await host.StartAsync();
        int port = new Uri(host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port;
        fake._host = host;
        fake.Endpoint = $"https://localhost:{port}";
        return fake;
    }

    /// <summary>
    ///     An open broker account with the full access, as T-Invest names it.
    /// </summary>
    public static Account Broker(string id, string name, AccountType type = AccountType.Tinkoff, AccessLevel access = AccessLevel.AccountAccessLevelFullAccess, AccountStatus status = AccountStatus.Open)
    {
        return new Account { Id = id, Name = name, Type = type, AccessLevel = access, Status = status };
    }

    /// <summary>
    ///     The accounts <c>GetAccounts</c> answers.
    /// </summary>
    public FakeTInvest Accounts(params Account[] accounts)
    {
        var answer = new GetAccountsResponse();
        answer.Accounts.AddRange(accounts);
        lock (_gate)
        {
            _known = [.. accounts.Select(account => account.Id)];
        }

        return Answer("GetAccounts", answer);
    }

    /// <summary>
    ///     The positions <c>GetPositions</c> answers: the roubles, the blocked roubles when given, and whether the broker counts
    ///     the limits anew.
    /// </summary>
    public FakeTInvest Positions(decimal? money, decimal? blocked = null, bool limitsLoading = false)
    {
        var answer = new PositionsResponse { LimitsLoadingInProgress = limitsLoading };
        if (money is { } rub)
        {
            answer.Money.Add(Rubles(rub));
        }

        if (blocked is { } held)
        {
            answer.Blocked.Add(Rubles(held));
        }

        return Answer("GetPositions", answer);
    }

    public FakeTInvest Answer(string method, IMessage answer)
    {
        lock (_gate)
        {
            _answers[method] = (_, _) => Task.FromResult(answer);
        }

        return this;
    }

    /// <summary>
    ///     The method refuses with the status, the number of the broker in the detail and the text of the broker in the trailer
    ///     <c>message</c>.
    /// </summary>
    public FakeTInvest Refuse(string method, StatusCode status, string detail)
    {
        lock (_gate)
        {
            _answers[method] = (_, _) => throw new RpcException(new Status(status, detail), new Metadata { { "message", BrokerText } });
        }

        return this;
    }

    /// <summary>
    ///     The method is answered by a page of HTML with the HTTP status <paramref name="status" /> and no gRPC status, as a
    ///     proxy, a CDN or a WAF in front of the broker answers.
    /// </summary>
    public FakeTInvest Html(string method, int status)
    {
        lock (_gate)
        {
            _pages[method] = status;
        }

        return this;
    }

    /// <summary>
    ///     The method answers nothing for <paramref name="silence" />, or until the call is given up.
    /// </summary>
    public FakeTInvest Silent(string method, TimeSpan silence)
    {
        lock (_gate)
        {
            Func<IMessage, ServerCallContext, Task<IMessage>> then = _answers[method];
            _answers[method] = async (request, context) =>
            {
                await Task.Delay(silence, context.CancellationToken);
                return await then(request, context);
            };
        }

        return this;
    }

    // A page of HTML in place of the answer of a method told by Html, before gRPC sees the call.
    private async Task Page(HttpContext context, Func<Task> next)
    {
        string method = context.Request.Path.Value?.Split('/').LastOrDefault() ?? "";
        int status;
        lock (_gate)
        {
            if (!_pages.TryGetValue(method, out status))
            {
                status = 0;
            }
        }

        if (status == 0)
        {
            await next();
            return;
        }

        context.Response.StatusCode = status;
        context.Response.ContentType = "text/html";
        await context.Response.WriteAsync($"<html><body><h1>{status}</h1>{BrokerText}</body></html>");
    }

    internal async Task<TResponse> Handle<TResponse>(string method, IMessage request, ServerCallContext context)
        where TResponse : IMessage
    {
        Func<IMessage, ServerCallContext, Task<IMessage>> answer = Begin(method, request, context);
        var response = (TResponse)await answer(request, context);
        if (RateHeaders is { } headers)
        {
            await context.WriteResponseHeadersAsync(headers);
        }

        return response;
    }

    // The record of a call and the checks that come before any answer: the token the broker does not take, the account the token
    // does not see. Returns the answer given for the method.
    private Func<IMessage, ServerCallContext, Task<IMessage>> Begin(string method, IMessage request, ServerCallContext context)
    {
        lock (_gate)
        {
            IReadOnlyDictionary<string, string> headers = context.RequestHeaders.ToDictionary(header => header.Key, header => header.Value, StringComparer.Ordinal);
            Calls.Add((method, headers, request, context.Deadline));
            if (headers.TryGetValue("authorization", out string? authorization) && _rejected.Contains(authorization))
            {
                throw new RpcException(new Status(StatusCode.Unauthenticated, "40003"), new Metadata { { "message", BrokerText } });
            }

            if (AccountOf(request) is { } account && !_known.Contains(account))
            {
                // As the real broker does, an account the token does not see is not answered for (second round of the review,
                // finding 4). Which status and number the real one gives is task 7.2; NOT_FOUND 50002 until then.
                throw new RpcException(new Status(StatusCode.NotFound, UnknownAccount), new Metadata { { "message", BrokerText } });
            }

            return _answers[method];
        }
    }

    // The account at the broker a request is about, for the requests that have one.
    private static string? AccountOf(IMessage request)
    {
        return request switch
        {
            GetMarginAttributesRequest margin => margin.AccountId,
            PositionsRequest positions => positions.AccountId,
            PostOrderRequest post => post.AccountId,
            GetOrderStateRequest state => state.AccountId,
            GetMaxLotsRequest maxLots => maxLots.AccountId,
            GetOrderPriceRequest price => price.AccountId,
            PostStopOrderRequest stop => stop.AccountId,
            GetStopOrdersRequest stops => stops.AccountId,
            CancelStopOrderRequest cancel => cancel.AccountId,
            GetOperationsByCursorRequest operations => operations.AccountId,
            OrderStateStreamRequest orders => orders.Accounts.FirstOrDefault(),
            PositionsStreamRequest positions => positions.Accounts.FirstOrDefault(),
            _ => null
        };
    }

    internal static Method<TRequest, TResponse> Unary<TRequest, TResponse>(string service, string name, MethodType type = MethodType.Unary)
        where TRequest : class, IMessage<TRequest>, new()
        where TResponse : class, IMessage<TResponse>, new()
    {
        var requests = new MessageParser<TRequest>(() => new TRequest());
        var responses = new MessageParser<TResponse>(() => new TResponse());
        return new Method<TRequest, TResponse>(
            type,
            service,
            name,
            Marshallers.Create(message => message.ToByteArray(), requests.ParseFrom),
            Marshallers.Create(message => message.ToByteArray(), responses.ParseFrom));
    }

    internal static MoneyValue Rubles(decimal value)
    {
        long units = (long)decimal.Truncate(value);
        return new MoneyValue { Currency = "rub", Units = units, Nano = (int)((value - units) * 1_000_000_000m) };
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            await _host.DisposeAsync();
        }
    }
}

/// <summary>
///     <c>UsersService</c> of the contract of T-Invest, bound by its names. gRPC of ASP.NET Core takes a method of a service
///     only as a virtual one of the type that binds it, as the generated bases have them.
/// </summary>
[BindServiceMethod(typeof(FakeUsersService), nameof(BindService))]
public class FakeUsersService(FakeTInvest fake)
{
    private const string Service = "tinkoff.public.invest.api.contract.v1.UsersService";

    public static void BindService(ServiceBinderBase binder, FakeUsersService? service)
    {
        binder.AddMethod(FakeTInvest.Unary<GetAccountsRequest, GetAccountsResponse>(Service, "GetAccounts"), service is null ? null! : service.GetAccounts);
        binder.AddMethod(FakeTInvest.Unary<GetInfoRequest, GetInfoResponse>(Service, "GetInfo"), service is null ? null! : service.GetInfo);
        binder.AddMethod(FakeTInvest.Unary<GetMarginAttributesRequest, GetMarginAttributesResponse>(Service, "GetMarginAttributes"), service is null ? null! : service.GetMarginAttributes);
    }

    public virtual Task<GetAccountsResponse> GetAccounts(GetAccountsRequest request, ServerCallContext context)
    {
        return fake.Handle<GetAccountsResponse>("GetAccounts", request, context);
    }

    public virtual Task<GetInfoResponse> GetInfo(GetInfoRequest request, ServerCallContext context)
    {
        return fake.Handle<GetInfoResponse>("GetInfo", request, context);
    }

    public virtual Task<GetMarginAttributesResponse> GetMarginAttributes(GetMarginAttributesRequest request, ServerCallContext context)
    {
        return fake.Handle<GetMarginAttributesResponse>("GetMarginAttributes", request, context);
    }
}

/// <summary>
///     <c>OperationsService</c> of the contract of T-Invest, bound by its names.
/// </summary>
[BindServiceMethod(typeof(FakeOperationsService), nameof(BindService))]
public class FakeOperationsService(FakeTInvest fake)
{
    private const string Service = "tinkoff.public.invest.api.contract.v1.OperationsService";

    public static void BindService(ServiceBinderBase binder, FakeOperationsService? service)
    {
        binder.AddMethod(FakeTInvest.Unary<PositionsRequest, PositionsResponse>(Service, "GetPositions"), service is null ? null! : service.GetPositions);
        binder.AddMethod(FakeTInvest.Unary<GetOperationsByCursorRequest, GetOperationsByCursorResponse>(Service, "GetOperationsByCursor"), service is null ? null! : service.GetOperationsByCursor);
    }

    public virtual async Task<PositionsResponse> GetPositions(PositionsRequest request, ServerCallContext context)
    {
        PositionsResponse answer = await fake.Handle<PositionsResponse>("GetPositions", request, context);
        return fake.WithSecurities(request.AccountId, answer);
    }

    public virtual Task<GetOperationsByCursorResponse> GetOperationsByCursor(GetOperationsByCursorRequest request, ServerCallContext context)
    {
        return fake.Handle<GetOperationsByCursorResponse>("GetOperationsByCursor", request, context);
    }
}
