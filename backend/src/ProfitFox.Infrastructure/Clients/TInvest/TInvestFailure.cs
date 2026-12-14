using Grpc.Core;

using ProfitFox.Application.Exceptions;

namespace ProfitFox.Infrastructure.Clients.TInvest;

/// <summary>
///     A call of T-Invest that failed in a way the caller tells by what it is: <see cref="Unknown" /> — no answer or an
///     answer that is no answer of the broker, so the call may have been done — or a refusal with its number
///     (<see cref="Code" />). A read turns it into <see cref="Read" />; a write turns it into an answer (design.md, decision
///     14). A token the broker does not take and the limit of requests are no such failure: they are thrown as their own
///     exceptions. It never has the token or the text of the broker.
/// </summary>
internal sealed class TInvestFailure(ExchangeException read, StatusCode status, string? code, bool unknown) : Exception(read.Message, read)
{
    /// <summary>
    ///     The exception a read throws.
    /// </summary>
    public ExchangeException Read { get; } = read;

    /// <summary>
    ///     The status of gRPC.
    /// </summary>
    public StatusCode Status { get; } = status;

    /// <summary>
    ///     The number of the broker; null when the detail was no number.
    /// </summary>
    public string? Code { get; } = code;

    /// <summary>
    ///     Whether the outcome of the call is not known.
    /// </summary>
    public bool Unknown { get; } = unknown;
}
