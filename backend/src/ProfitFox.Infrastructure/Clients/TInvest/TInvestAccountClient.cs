using Grpc.Core;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Services.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts.Enums;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

using Tinkoff.InvestApi.V1;

namespace ProfitFox.Infrastructure.Clients.TInvest;

/// <summary>
///     The reads of T-Invest with the token of an account (change add-tinvest-accounts, design.md, decisions 2 and 5) over the
///     generated clients of <c>UsersService</c> — <c>GetAccounts</c>, <c>GetMarginAttributes</c>, <c>GetInfo</c> — and of
///     <c>OperationsService</c> — <c>GetPositions</c>. Every call carries <c>authorization: Bearer</c> with the token of that
///     call and <c>x-app-name</c>, and a deadline of <see cref="TInvestSettings.CallTimeout" />. The token is in no field of
///     the client. One attempt per call: the owner waits for the answer.
/// </summary>
/// <remarks>
///     A refusal is told by its gRPC status and the number of the broker in <c>Status.Detail</c>; the text of the broker —
///     in the trailers, or in the detail when that is no number — goes neither to the journal nor to an exception. Neither an
///     exception of the client nor a record of its journal carries the token.
/// </remarks>
internal sealed class TInvestAccountClient(TInvestChannel channel, TInvestSettings settings, ILogger<TInvestAccountClient>? logger = null) : ITInvestAccountReader
{
    /// <summary>
    ///     The number of the broker for «margin trading is not available» (the adapter of <c>ProfitGraph</c>; checked on the
    ///     account of the owner by task 7.2), taken with any gRPC status.
    /// </summary>
    public const string MarginUnavailable = "30051";

    /// <summary>
    ///     The name of the root file the journal points to when the certificate of the server is not trusted.
    /// </summary>
    public const string RootFileName = "Clients/TInvest/Certificates/russian_trusted_root_ca.cer";

    /// <summary>
    ///     How the detail of a status begins when Grpc.Net.Client itself made the status of an HTTP answer that is not gRPC — a
    ///     page of a proxy, a CDN or a WAF — and no broker wrote it (third round of the review, finding 1).
    /// </summary>
    public const string NotGrpc = "Bad gRPC response. HTTP status code:";

    // The code of a refusal without the number of the broker.
    private const string NoCode = "—";

    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;
    private readonly UsersService.UsersServiceClient _users = new UsersService.UsersServiceClient(channel.Channel);
    private readonly OperationsService.OperationsServiceClient _operations = new OperationsService.OperationsServiceClient(channel.Channel);

    public async Task<IReadOnlyList<BrokerAccountInfo>> AccountsAsync(string token, CancellationToken cancellationToken)
    {
        GetAccountsResponse answer = await Call("GetAccounts", token, () => _users.GetAccountsAsync(new GetAccountsRequest(), Options(token, cancellationToken)).ResponseAsync, cancellationToken);
        return [.. answer.Accounts.Select(account => new BrokerAccountInfo(account.Id, account.Name, Kind(account.Type), Status(account.Status), Access(account.AccessLevel)))];
    }

    public async Task<MarginTrading> MarginAsync(string token, string brokerAccount, CancellationToken cancellationToken)
    {
        try
        {
            await _users.GetMarginAttributesAsync(new GetMarginAttributesRequest { AccountId = brokerAccount }, Options(token, cancellationToken));
            return MarginTrading.Enabled;
        }
        catch (RpcException exception) when (Code(exception.Status) == MarginUnavailable)
        {
            // The number decides, whatever gRPC status it comes with (second round of the review, finding 5).
            return MarginTrading.Disabled;
        }
        catch (RpcException exception) when (!Rejected(exception.Status) && !NotOfTheBroker(exception.Status) && !Unavailable(exception.StatusCode) && Untrusted(exception.Status.DebugException) is null)
        {
            _logger.LogWarning("T-Invest refused GetMarginAttributes: {Status}, code {Code}; the margin trading is not known", exception.StatusCode, Code(exception.Status));
            return MarginTrading.Unknown;
        }
        catch (RpcException exception)
        {
            throw Refusal("GetMarginAttributes", exception, token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Silent("GetMarginAttributes");
        }
    }

    public async Task<TInvestFree> FreeAsync(string token, string brokerAccount, CancellationToken cancellationToken)
    {
        PositionsResponse positions = await Call("GetPositions", token, () => _operations.GetPositionsAsync(new PositionsRequest { AccountId = brokerAccount }, Options(token, cancellationToken)).ResponseAsync, cancellationToken);
        if (positions.LimitsLoadingInProgress)
        {
            return TInvestFree.LimitsLoading;
        }

        // The cautious side (design.md, decision 5): whether the blocked roubles are within the money is not told, so they are
        // taken away; the bench would rather show less than promise more.
        if (Rubles(positions.Money) is not { } money)
        {
            _logger.LogWarning("T-Invest sent no roubles of the account in GetPositions");
            throw new ExchangeException("Т-Инвест не прислал рубли счёта") { Exchange = Exchange.TInvest };
        }

        return new TInvestFree(money - (Rubles(positions.Blocked) ?? 0m));
    }

    public async Task<string?> TariffAsync(string token, CancellationToken cancellationToken)
    {
        GetInfoResponse info = await Call("GetInfo", token, () => _users.GetInfoAsync(new GetInfoRequest(), Options(token, cancellationToken)).ResponseAsync, cancellationToken);
        return string.IsNullOrWhiteSpace(info.Tariff) ? null : info.Tariff;
    }

    // The headers of a call: the token of this call and the name of the application; the deadline of the settings. A token
    // that cannot go into a header is refused before any header is built (second round of the review, finding 7): the
    // exceptions of the channel and of HttpClient about a header may carry its value.
    private CallOptions Options(string token, CancellationToken cancellationToken)
    {
        if (!TInvestAccountRules.IsHeaderValue(token))
        {
            _logger.LogWarning("T-Invest is not called: the token has a space, a line break, a control or a letter beyond ASCII");
            throw new ExchangeKeyRejectedException("Т-Инвест не примет токен: в нём пробел, перевод строки или буква не из ASCII") { Exchange = Exchange.TInvest };
        }

        var headers = new Metadata { { "authorization", $"Bearer {token}" }, { "x-app-name", settings.AppName } };
        return new CallOptions(headers, DateTime.UtcNow.Add(settings.CallTimeout), cancellationToken);
    }

    // The channel throws OperationCanceledException both for a call the bench cancelled and for one past its deadline; only the
    // first is a cancellation.
    private async Task<T> Call<T>(string call, string token, Func<Task<T>> send, CancellationToken cancellationToken)
    {
        try
        {
            return await send();
        }
        catch (RpcException exception)
        {
            throw Refusal(call, exception, token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Silent(call);
        }
    }

    /// <summary>
    ///     A call past its deadline (spec exchange-accounts «Т-Инвест молчит»): the broker is unavailable.
    /// </summary>
    private ExchangeUnavailableException Silent(string call)
    {
        _logger.LogWarning("T-Invest is unavailable for {Call}: DeadlineExceeded, no answer within {Timeout}", call, settings.CallTimeout);
        return new ExchangeUnavailableException("T-Invest is unavailable: DeadlineExceeded") { Exchange = Exchange.TInvest };
    }

    /// <summary>
    ///     The refusal of design.md, decision 5, written to the journal with the call, the status and the number of the broker.
    /// </summary>
    private ExchangeException Refusal(string call, RpcException exception, string token)
    {
        string code = Code(exception.Status);
        if (Untrusted(exception.Status.DebugException) is { } certificate)
        {
            // A chain or a name the validation of the bench did not take (second round of the review, finding 2): not a broker
            // that does not answer, and a repeat does not help until the root is trusted. Any other failure of the handshake
            // — the version of TLS, an alert from the way — is a broker that is unavailable, below (third round, finding 2).
            _logger.LogWarning(
                "T-Invest is not trusted for {Call}: {Cause}; the channel trusts the system store and the root file {RootFile}",
                call,
                certificate.Message,
                RootFileName);
            return new ExchangeUntrustedException("T-Invest is not trusted: the TLS connection failed on the certificate of the server", certificate) { Exchange = Exchange.TInvest, Problem = certificate.Problem };
        }

        if (NotOfTheBroker(exception.Status))
        {
            // An HTTP 401 or 403 that is no answer of gRPC (second round of the review, finding 3) is not T-Invest refusing the
            // token: a proxy, a CDN or a WAF answered in its place, and its page is not written down. The HTTP status is the
            // rest of the detail the channel itself wrote.
            string http = exception.Status.Detail[NotGrpc.Length..].Trim();
            _logger.LogWarning("T-Invest is unavailable for {Call}: {Status}, an HTTP {Http} answer that is not gRPC, not an answer of T-Invest", call, exception.StatusCode, http);
            return new ExchangeUnavailableException($"T-Invest is unavailable: {exception.StatusCode}, an HTTP {http} answer that is not gRPC") { Exchange = Exchange.TInvest };
        }

        if (Unavailable(exception.StatusCode))
        {
            // The reason of a channel that did not answer — the connection — is the innermost exception of the channel, which
            // has no header of the call.
            _logger.LogWarning("T-Invest is unavailable for {Call}: {Status}, code {Code}, {Reason}", call, exception.StatusCode, code, exception.Status.DebugException is { } debug ? Cause(debug, token) : "no answer");
            return new ExchangeUnavailableException($"T-Invest is unavailable: {exception.StatusCode}") { Exchange = Exchange.TInvest };
        }

        _logger.LogWarning("T-Invest refused {Call}: {Status}, code {Code}", call, exception.StatusCode, code);
        return Rejected(exception.Status)
            ? new ExchangeKeyRejectedException($"Т-Инвест не принимает токен (код {code})") { Exchange = Exchange.TInvest }
            : new ExchangeException($"Т-Инвест отказал в {call}: {exception.StatusCode}, код {code}") { Exchange = Exchange.TInvest };
    }

    // The certificate the validation of the bench itself refused, somewhere within the exception of the channel: the mark
    // the validation callback throws. Another AuthenticationException — a handshake that failed on anything else — is not it.
    private static TInvestCertificateRejectedException? Untrusted(Exception? exception)
    {
        for (Exception? inner = exception; inner is not null; inner = inner.InnerException)
        {
            if (inner is TInvestCertificateRejectedException certificate)
            {
                return certificate;
            }
        }

        return null;
    }

    // The innermost exception as its type and its text: «see inner exception» tells nothing in the journal. The token of the
    // call is cut out of the text, should a header ever be quoted in it.
    private static string Cause(Exception exception, string token)
    {
        Exception innermost = exception;
        while (innermost.InnerException is { } inner)
        {
            innermost = inner;
        }

        string text = token.Length > 0 ? innermost.Message.Replace(token, "…", StringComparison.Ordinal) : innermost.Message;
        return $"{innermost.GetType().Name}: {text}";
    }

    // A token T-Invest does not take: UNAUTHENTICATED or PERMISSION_DENIED the broker answered, whatever its detail — its
    // number, a text or nothing (third round of the review, finding 1): whether the detail is always a number is not known
    // before task 7.2, and a revoked token must not read as a broker that does not answer.
    private static bool Rejected(Status status)
    {
        return status.StatusCode is StatusCode.Unauthenticated or StatusCode.PermissionDenied && !NotOfTheBroker(status);
    }

    // The same statuses the channel itself made of an HTTP 401 or 403 that is no answer of gRPC: told by the detail
    // Grpc.Net.Client writes for it, which no broker writes.
    private static bool NotOfTheBroker(Status status)
    {
        return status.StatusCode is StatusCode.Unauthenticated or StatusCode.PermissionDenied && status.Detail is { } detail && detail.StartsWith(NotGrpc, StringComparison.Ordinal);
    }

    private static bool Unavailable(StatusCode status)
    {
        return status is StatusCode.Unavailable or StatusCode.Internal or StatusCode.Aborted or StatusCode.DeadlineExceeded or StatusCode.ResourceExhausted;
    }

    // The number of the broker in Status.Detail; anything that is not a number is not told, as it may be the text of the
    // broker.
    private static string Code(Status status)
    {
        return status.Detail is { Length: > 0 and <= 10 } detail && detail.All(char.IsAsciiDigit) ? detail : NoCode;
    }

    // The roubles of a list of money of T-Invest; null when there is no line of roubles.
    private static decimal? Rubles(IEnumerable<MoneyValue> money)
    {
        MoneyValue? rub = money.FirstOrDefault(value => string.Equals(value.Currency, "rub", StringComparison.OrdinalIgnoreCase));
        return rub is null ? null : rub.Units + (rub.Nano / 1_000_000_000m);
    }

    private static BrokerAccountKind Kind(AccountType type)
    {
        return type switch
        {
            AccountType.Tinkoff => BrokerAccountKind.Broker,
            AccountType.TinkoffIis => BrokerAccountKind.Iis,
            AccountType.InvestBox => BrokerAccountKind.InvestBox,
            _ => BrokerAccountKind.Other
        };
    }

    private static BrokerAccountStatus Status(AccountStatus status)
    {
        return status switch
        {
            AccountStatus.New => BrokerAccountStatus.New,
            AccountStatus.Open => BrokerAccountStatus.Open,
            AccountStatus.Closed => BrokerAccountStatus.Closed,
            _ => BrokerAccountStatus.Unknown
        };
    }

    private static BrokerAccess Access(AccessLevel access)
    {
        return access switch
        {
            AccessLevel.AccountAccessLevelFullAccess => BrokerAccess.Full,
            AccessLevel.AccountAccessLevelReadOnly => BrokerAccess.ReadOnly,
            _ => BrokerAccess.None
        };
    }
}
