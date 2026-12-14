using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace ProfitFox.Infrastructure.Clients.TInvest;

/// <summary>
///     The metrics of the calls to T-Invest (change take-moex-idea-trades, design.md, decision 19): a counter of requests by
///     the group, the method and the outcome, and the limit and the remainder of the group as the broker tells them in the
///     headers <c>x-ratelimit-limit</c> and <c>x-ratelimit-remaining</c>. No tag carries the token or the account. The bench
///     has no exporter of metrics yet: this is the <see cref="Meter" /> a listener or the exporter of the host picks up.
/// </summary>
internal sealed class TInvestMetrics : IDisposable
{
    /// <summary>
    ///     The name of the meter.
    /// </summary>
    public const string MeterName = "ProfitFox.TInvest";

    /// <summary>
    ///     The call went and the broker answered.
    /// </summary>
    public const string Ok = "ok";

    /// <summary>
    ///     The call did not go or was cut off for the limit of requests: the budget of the bench or <c>RESOURCE_EXHAUSTED</c>.
    /// </summary>
    public const string RateLimited = "rate_limited";

    /// <summary>
    ///     The call failed.
    /// </summary>
    public const string Error = "error";

    /// <summary>
    ///     A stream that was open is lost.
    /// </summary>
    public const string Lost = "lost";

    private readonly Meter _meter = new Meter(MeterName);
    private readonly Counter<long> _requests;
    private readonly ConcurrentDictionary<TInvestGroup, long> _limits = new ConcurrentDictionary<TInvestGroup, long>();
    private readonly ConcurrentDictionary<TInvestGroup, long> _remaining = new ConcurrentDictionary<TInvestGroup, long>();

    public TInvestMetrics()
    {
        _requests = _meter.CreateCounter<long>("tinvest.requests", description: "Requests to T-Invest by group, method and outcome");
        _meter.CreateObservableGauge("tinvest.ratelimit.limit", () => Measurements(_limits), description: "The limit of requests of the group the broker named");
        _meter.CreateObservableGauge("tinvest.ratelimit.remaining", () => Measurements(_remaining), description: "The requests of the group the broker said were left");
    }

    /// <summary>
    ///     Counts a call.
    /// </summary>
    public void Record(TInvestGroup group, string method, string outcome)
    {
        _requests.Add(1, new KeyValuePair<string, object?>("group", group.ToString()), new KeyValuePair<string, object?>("method", method), new KeyValuePair<string, object?>("outcome", outcome));
    }

    /// <summary>
    ///     Keeps the limit and the remainder of the group the broker told, each when it did.
    /// </summary>
    public void Limits(TInvestGroup group, long? limit, long? remaining)
    {
        if (limit is { } total)
        {
            _limits[group] = total;
        }

        if (remaining is { } left)
        {
            _remaining[group] = left;
        }
    }

    public void Dispose()
    {
        _meter.Dispose();
    }

    private static IEnumerable<Measurement<long>> Measurements(ConcurrentDictionary<TInvestGroup, long> values)
    {
        return [.. values.Select(value => new Measurement<long>(value.Value, new KeyValuePair<string, object?>("group", value.Key.ToString())))];
    }
}
