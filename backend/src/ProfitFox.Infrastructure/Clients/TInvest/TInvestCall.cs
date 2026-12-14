using Grpc.Core;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Services.Accounts;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Infrastructure.Clients.TInvest;

/// <summary>
///     The one wrapper of the unary calls to T-Invest (change take-moex-idea-trades, design.md, decisions 14 and 15): the
///     request goes through <see cref="TInvestRequestGate" />, with <c>authorization: Bearer</c> of the token of the call,
///     <c>x-app-name</c> and the deadline <see cref="TInvestSettings.CallTimeout" />, and is counted by
///     <see cref="TInvestMetrics" />. The status of gRPC and the number of the broker become the exceptions the ports name: a
///     token the broker does not take — <see cref="ExchangeKeyRejectedException" />; the limit of requests —
///     <see cref="ExchangePausedException" />, the group paused for the seconds of <c>x-ratelimit-reset</c>; anything else —
///     <see cref="TInvestFailure" />. A call the bench cancels is an <see cref="OperationCanceledException" />, not a refusal.
///     The trailers are read for the number and the limits and are not written to the journal.
/// </summary>
internal sealed class TInvestCall(TInvestSettings settings, TInvestRequestGate gate, TInvestMetrics metrics, ILogger? logger = null)
{
    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    /// <summary>
    ///     Sends a unary call.
    /// </summary>
    /// <param name="credentials">The token and the account of the call.</param>
    /// <param name="group">The group of the methods the limiter counts the call in.</param>
    /// <param name="method">The name of the method, in the journal and the tags of the metrics.</param>
    /// <param name="send">Starts the call with the options given.</param>
    /// <param name="cancellationToken">The cancellation of the bench.</param>
    /// <param name="expected">The number of the broker that is an answer, not a failure — counted as ok.</param>
    /// <exception cref="ExchangeKeyRejectedException">The broker does not take the token.</exception>
    /// <exception cref="ExchangePausedException">The budget of the group is spent or the group is paused.</exception>
    /// <exception cref="TInvestFailure">No answer, or a refusal with its number.</exception>
    public async Task<TResponse> SendAsync<TResponse>(
        ExchangeCredentials credentials,
        TInvestGroup group,
        string method,
        Func<CallOptions, AsyncUnaryCall<TResponse>> send,
        CancellationToken cancellationToken,
        string? expected = null)
    {
        CallOptions options = Open(credentials, group, method, DateTime.UtcNow.Add(settings.CallTimeout), cancellationToken);
        try
        {
            using AsyncUnaryCall<TResponse> call = send(options);
            TResponse response = await call.ResponseAsync;
            Limits(group, await call.ResponseHeadersAsync);
            metrics.Record(group, method, TInvestMetrics.Ok);
            return response;
        }
        catch (RpcException exception) when (cancellationToken.IsCancellationRequested && exception.StatusCode == StatusCode.Cancelled)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (RpcException exception)
        {
            throw Refusal(credentials.Secret, group, method, exception, expected);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw Silent(group, method);
        }
    }

    /// <summary>
    ///     Counts the request in its group and builds the options of a call: the headers, and the deadline — none for a stream.
    /// </summary>
    /// <exception cref="ExchangeKeyRejectedException">The token cannot go into a header.</exception>
    /// <exception cref="ExchangePausedException">The budget of the group is spent or the group is paused.</exception>
    public CallOptions Open(ExchangeCredentials credentials, TInvestGroup group, string method, DateTime? deadline, CancellationToken cancellationToken)
    {
        string token = credentials.Secret;
        if (!TInvestAccountRules.IsHeaderValue(token))
        {
            _logger.LogWarning("T-Invest is not called: the token has a space, a line break, a control or a letter beyond ASCII");
            metrics.Record(group, method, TInvestMetrics.Error);
            throw new ExchangeKeyRejectedException("Т-Инвест не примет токен: в нём пробел, перевод строки или буква не из ASCII") { Exchange = Exchange.TInvest };
        }

        try
        {
            gate.Enter(token, group);
        }
        catch (ExchangePausedException paused)
        {
            _logger.LogInformation("T-Invest is not called for {Call}: {Group} is limited until {RetryAt:HH:mm:ss} UTC", method, group, paused.RetryAt);
            metrics.Record(group, method, TInvestMetrics.RateLimited);
            throw;
        }

        var headers = new Metadata { { "authorization", $"Bearer {token}" }, { "x-app-name", settings.AppName } };
        return new CallOptions(headers, deadline, cancellationToken);
    }

    /// <summary>
    ///     Keeps the limit and the remainder of the group from the headers of an answer, when the broker sent them.
    /// </summary>
    public void Limits(TInvestGroup group, Metadata? headers)
    {
        if (headers is null)
        {
            return;
        }

        metrics.Limits(group, TInvestStatuses.Number(headers, "x-ratelimit-limit"), TInvestStatuses.Number(headers, "x-ratelimit-remaining"));
    }

    /// <summary>
    ///     The refusal of a status of gRPC by the table of design.md, decision 14, counted and written to the journal with the
    ///     call, the status and the number, never with the text of the broker.
    /// </summary>
    private Exception Refusal(string token, TInvestGroup group, string method, RpcException exception, string? expected)
    {
        string? code = TInvestStatuses.Code(exception.Status);
        Limits(group, exception.Trailers);
        if (TInvestStatuses.Untrusted(exception.Status.DebugException) is { } certificate)
        {
            metrics.Record(group, method, TInvestMetrics.Error);
            _logger.LogWarning("T-Invest is not trusted for {Call}: {Cause}; the channel trusts the system store and the root file {RootFile}", method, certificate.Message, TInvestAccountClient.RootFileName);
            return new TInvestFailure(
                new ExchangeUntrustedException("T-Invest is not trusted: the TLS connection failed on the certificate of the server", certificate) { Exchange = Exchange.TInvest, Problem = certificate.Problem },
                exception.StatusCode,
                code,
                true);
        }

        if (TInvestStatuses.NotOfTheBroker(exception.Status))
        {
            metrics.Record(group, method, TInvestMetrics.Error);
            string http = exception.Status.Detail[TInvestAccountClient.NotGrpc.Length..].Trim();
            _logger.LogWarning("T-Invest is unavailable for {Call}: {Status}, an HTTP {Http} answer that is not gRPC, not an answer of T-Invest", method, exception.StatusCode, http);
            return new TInvestFailure(
                new ExchangeUnavailableException($"T-Invest is unavailable: {exception.StatusCode}, an HTTP {http} answer that is not gRPC") { Exchange = Exchange.TInvest },
                exception.StatusCode,
                code,
                true);
        }

        if (TInvestStatuses.Rejected(exception.Status))
        {
            metrics.Record(group, method, TInvestMetrics.Error);
            _logger.LogWarning("T-Invest refused {Call}: {Status}, code {Code}", method, exception.StatusCode, code ?? "—");
            return new ExchangeKeyRejectedException($"Т-Инвест не принимает токен (код {code ?? "—"})") { Exchange = Exchange.TInvest };
        }

        if (exception.StatusCode == StatusCode.ResourceExhausted)
        {
            DateTimeOffset retryAt = gate.Pause(token, group, TInvestStatuses.Reset(exception.Trailers));
            metrics.Record(group, method, TInvestMetrics.RateLimited);
            _logger.LogWarning("T-Invest limited {Call}: {Group} is paused until {RetryAt:HH:mm:ss} UTC", method, group, retryAt);
            return new ExchangePausedException(retryAt, group.ToString()) { Exchange = Exchange.TInvest };
        }

        if (TInvestStatuses.Unknown(exception.StatusCode))
        {
            metrics.Record(group, method, TInvestMetrics.Error);
            _logger.LogWarning("T-Invest is unavailable for {Call}: {Status}, code {Code}", method, exception.StatusCode, code ?? "—");
            return new TInvestFailure(new ExchangeUnavailableException($"T-Invest is unavailable: {exception.StatusCode}") { Exchange = Exchange.TInvest }, exception.StatusCode, code, true);
        }

        metrics.Record(group, method, code is not null && code == expected ? TInvestMetrics.Ok : TInvestMetrics.Error);
        _logger.LogWarning("T-Invest refused {Call}: {Status}, code {Code}", method, exception.StatusCode, code ?? "—");
        string reason = code is null ? $"{exception.StatusCode}" : TInvestRefusals.Reason(code);
        return new TInvestFailure(new ExchangeException($"Т-Инвест отказал в {method}: {reason}") { Exchange = Exchange.TInvest }, exception.StatusCode, code, false);
    }

    /// <summary>
    ///     A call past its deadline: the broker did not answer, and what became of the call is not known.
    /// </summary>
    private TInvestFailure Silent(TInvestGroup group, string method)
    {
        metrics.Record(group, method, TInvestMetrics.Error);
        _logger.LogWarning("T-Invest is unavailable for {Call}: DeadlineExceeded, no answer within {Timeout}", method, settings.CallTimeout);
        return new TInvestFailure(new ExchangeUnavailableException("T-Invest is unavailable: DeadlineExceeded") { Exchange = Exchange.TInvest }, StatusCode.DeadlineExceeded, null, true);
    }
}
