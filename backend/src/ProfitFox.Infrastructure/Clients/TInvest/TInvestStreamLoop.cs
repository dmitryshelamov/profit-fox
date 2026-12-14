using Grpc.Core;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;

namespace ProfitFox.Infrastructure.Clients.TInvest;

/// <summary>
///     One stream call of a session: reads until the stream ends, is silent or fails, and calls <c>opened</c> when the first
///     message came.
/// </summary>
internal delegate Task TInvestStreamReader(ExchangeCredentials credentials, Action opened, CancellationToken cancellationToken);

/// <summary>
///     What the streams of T-Invest share (change take-moex-idea-trades, design.md, decision 11): the package does not
///     reconnect by itself, so the adapter does. A stream that is silent for 90 seconds or has ended is lost and is opened
///     again after 1, 2, 5, 10, then every 30 seconds, the token asked for anew at each opening; any exception in the loop of
///     reading is a break and a new opening, the loop ends only by cancellation. A session is one or two stream calls that live
///     and die together. The caller is told <see cref="ExchangeStreamState.Lost" /> on a break, <see cref="ExchangeStreamState.Restored" />
///     once all calls are open again, and <see cref="ExchangeStreamState.Closed" /> when nobody gives a token any more. A
///     break at night, when the broker cuts the stream every 10–30 minutes, is the norm and goes to the journal as information.
/// </summary>
internal sealed class TInvestStreamLoop(TInvestCall call, TInvestRequestGate gate, TInvestMetrics metrics, TimeProvider time, ILogger? logger = null)
{
    /// <summary>
    ///     The ping the stream is asked for, set at each stream: the default of <c>OrderStateStream</c> is 120 seconds, longer
    ///     than the silence taken for a lost stream.
    /// </summary>
    public static readonly TimeSpan Ping = TimeSpan.FromSeconds(30);

    /// <summary>
    ///     The silence after which a stream is taken for lost.
    /// </summary>
    public static readonly TimeSpan Silence = TimeSpan.FromSeconds(90);

    /// <summary>
    ///     The waits before the first openings again; the last one repeats.
    /// </summary>
    public static readonly IReadOnlyList<TimeSpan> Backoff = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];

    // The night of the exchange: from midnight to seven in the morning at Moscow, where the sessions are not.
    private static readonly TimeSpan MoscowOffset = TimeSpan.FromHours(3);
    private static readonly int NightEndsHour = 7;

    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    /// <summary>
    ///     Starts the loop of a stream and returns its subscription; disposing of it ends the loop and closes the calls.
    /// </summary>
    public IExchangeSubscription Start(
        string name,
        Func<CancellationToken, Task<ExchangeCredentials?>> credentials,
        IReadOnlyList<TInvestStreamReader> readers,
        Action<ExchangeStreamState> onState,
        CancellationToken cancellationToken)
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var run = Task.Run(() => RunAsync(name, credentials, readers, onState, cancellation.Token), CancellationToken.None);
        return new Subscription(cancellation, run);
    }

    /// <summary>
    ///     Reads one stream call: the first message is the open stream, a silence of <see cref="Silence" /> is a break, and a
    ///     handler that throws is a break too. The calls are counted by the outcome: the open one is ok, a failure before the
    ///     first message an error or rate limited, a loss after it lost.
    /// </summary>
    public async Task PumpAsync<T>(
        ExchangeCredentials credentials,
        TInvestGroup group,
        string method,
        Func<CallOptions, AsyncServerStreamingCall<T>> open,
        Action<T> handle,
        Action opened,
        CancellationToken cancellationToken)
    {
        using var silence = new CancellationTokenSource(Silence, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, silence.Token);
        CallOptions options = call.Open(credentials, group, method, null, linked.Token);
        bool first = true;
        try
        {
            using AsyncServerStreamingCall<T> stream = open(options);
            while (await stream.ResponseStream.MoveNext(linked.Token))
            {
                silence.CancelAfter(Silence);
                if (first)
                {
                    first = false;
                    metrics.Record(group, method, TInvestMetrics.Ok);
                    opened();
                }

                handle(stream.ResponseStream.Current);
            }

            throw new IOException($"The stream {method} ended");
        }
        catch (OperationCanceledException) when (silence.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            metrics.Record(group, method, first ? TInvestMetrics.Error : TInvestMetrics.Lost);
            throw new TimeoutException($"The stream {method} was silent for {Silence.TotalSeconds:0} seconds");
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            string outcome;
            if (exception is RpcException { StatusCode: StatusCode.ResourceExhausted } limited)
            {
                gate.Pause(credentials.Secret, group, TInvestStatuses.Reset(limited.Trailers));
                outcome = first ? TInvestMetrics.RateLimited : TInvestMetrics.Lost;
            }
            else
            {
                outcome = first ? TInvestMetrics.Error : TInvestMetrics.Lost;
            }

            metrics.Record(group, method, outcome);
            throw;
        }
    }

    /// <summary>
    ///     How the journal and the caller are told about a break: its kind without the token or the text of the broker.
    /// </summary>
    public static string Describe(Exception exception)
    {
        return exception switch
        {
            RpcException rpc => $"{rpc.StatusCode}, code {TInvestStatuses.Code(rpc.Status) ?? "—"}",
            ExchangeException or TimeoutException or IOException => exception.Message,
            _ => exception.GetType().Name
        };
    }

    private async Task RunAsync(
        string name,
        Func<CancellationToken, Task<ExchangeCredentials?>> credentials,
        IReadOnlyList<TInvestStreamReader> readers,
        Action<ExchangeStreamState> onState,
        CancellationToken cancellationToken)
    {
        int attempt = 0;
        bool lost = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                // The token is read at each opening: the account whose trades were open may have none now, or its token may be
                // refused.
                ExchangeCredentials? opening = await credentials(cancellationToken);
                if (opening is null)
                {
                    Tell(name, onState, ExchangeStreamState.Closed);
                    return;
                }

                await SessionAsync(opening, readers, Opened, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                TimeSpan wait = Backoff[Math.Min(attempt, Backoff.Count - 1)];
                attempt++;
                if (exception is ExchangePausedException paused && paused.RetryAt - time.GetUtcNow() is var limited && limited > wait)
                {
                    wait = limited;
                }

                Broke(name, exception, wait);
                if (!lost)
                {
                    lost = true;
                    Tell(name, onState, ExchangeStreamState.Lost);
                }

                try
                {
                    await Task.Delay(wait, time, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        return;

        void Opened()
        {
            attempt = 0;
            if (lost)
            {
                lost = false;
                Tell(name, onState, ExchangeStreamState.Restored);
            }
        }
    }

    // The calls of a session live and die together: one that ends or fails ends the session, whatever the others do.
    private static async Task SessionAsync(ExchangeCredentials credentials, IReadOnlyList<TInvestStreamReader> readers, Action allOpened, CancellationToken cancellationToken)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        int opened = 0;
        Task[] tasks = [.. readers.Select(reader => Task.Run(() => reader(credentials, Open, session.Token), CancellationToken.None))];
        try
        {
            await await Task.WhenAny(tasks);
            throw new IOException("The stream ended");
        }
        finally
        {
            await session.CancelAsync();
            try
            {
                await Task.WhenAll(tasks);
            }
            catch (Exception)
            {
                // The first failure is the one told; the calls cancelled with it only follow.
            }
        }

        void Open()
        {
            if (Interlocked.Increment(ref opened) == readers.Count)
            {
                allOpened();
            }
        }
    }

    private void Broke(string name, Exception exception, TimeSpan wait)
    {
        bool night = time.GetUtcNow().ToOffset(MoscowOffset).Hour < NightEndsHour;
        _logger.Log(
            night ? LogLevel.Information : LogLevel.Warning,
            "The stream {Name} of T-Invest broke: {Reason}; it is opened again in {Wait}",
            name,
            Describe(exception),
            wait);
    }

    private void Tell(string name, Action<ExchangeStreamState> onState, ExchangeStreamState state)
    {
        try
        {
            onState(state);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "The caller of the stream {Name} of T-Invest failed on the state {State}", name, state);
        }
    }

    private sealed class Subscription(CancellationTokenSource cancellation, Task run) : IExchangeSubscription
    {
        public async ValueTask DisposeAsync()
        {
            await cancellation.CancelAsync();
            try
            {
                await run;
            }
            catch (Exception)
            {
                // The loop ends by cancellation.
            }

            cancellation.Dispose();
        }
    }
}
