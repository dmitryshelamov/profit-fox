using Grpc.Core;

namespace ProfitFox.Infrastructure.Clients.TInvest;

/// <summary>
///     How the statuses of gRPC and the number of the broker are told apart (change take-moex-idea-trades, design.md, decision
///     14), as <see cref="TInvestAccountClient" /> tells them for the reads of the accounts: the number in <c>Status.Detail</c>,
///     and nothing else of the detail, as it may be the text of the broker.
/// </summary>
internal static class TInvestStatuses
{
    /// <summary>
    ///     The number of the broker in <c>Status.Detail</c>; null when the detail is no number.
    /// </summary>
    public static string? Code(Status status)
    {
        return status.Detail is { Length: > 0 and <= 10 } detail && detail.All(char.IsAsciiDigit) ? detail : null;
    }

    /// <summary>
    ///     A token T-Invest does not take: <c>UNAUTHENTICATED</c> or <c>PERMISSION_DENIED</c> the broker answered.
    /// </summary>
    public static bool Rejected(Status status)
    {
        return status.StatusCode is StatusCode.Unauthenticated or StatusCode.PermissionDenied && !NotOfTheBroker(status);
    }

    /// <summary>
    ///     The same statuses Grpc.Net.Client made of an HTTP 401 or 403 that is no answer of gRPC: a proxy, a CDN or a WAF.
    /// </summary>
    public static bool NotOfTheBroker(Status status)
    {
        return status.StatusCode is StatusCode.Unauthenticated or StatusCode.PermissionDenied && status.Detail is { } detail && detail.StartsWith(TInvestAccountClient.NotGrpc, StringComparison.Ordinal);
    }

    /// <summary>
    ///     The statuses after which the outcome of a call is not known: the broker may or may not have done it.
    /// </summary>
    public static bool Unknown(StatusCode status)
    {
        return status is StatusCode.Unavailable or StatusCode.Internal or StatusCode.Aborted or StatusCode.DeadlineExceeded;
    }

    /// <summary>
    ///     The certificate the validation of the bench itself refused, somewhere within the exception of the channel.
    /// </summary>
    public static TInvestCertificateRejectedException? Untrusted(Exception? exception)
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

    /// <summary>
    ///     The seconds <c>x-ratelimit-reset</c> names; null when there is none or it is no number.
    /// </summary>
    public static int? Reset(Metadata? trailers)
    {
        return Number(trailers, "x-ratelimit-reset") is { } seconds ? (int)Math.Clamp(seconds, 0, int.MaxValue) : null;
    }

    /// <summary>
    ///     A numeric header of the answer; null when there is none or it is no number.
    /// </summary>
    public static long? Number(Metadata? headers, string key)
    {
        string? value = headers?.GetValue(key);
        return long.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long number) ? number : null;
    }
}
