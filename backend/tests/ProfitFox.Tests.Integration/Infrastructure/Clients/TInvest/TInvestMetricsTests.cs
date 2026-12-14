using System.Diagnostics.Metrics;

using Grpc.Core;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Infrastructure.Clients.TInvest;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.TInvest;

/// <summary>
///     Change take-moex-idea-trades, task 5.6 (design.md, decision 19): the counter of the calls to T-Invest by the group, the
///     method and the outcome, and the limit and the remainder of the group the broker told; seen by a listener of the meter.
///     No tag carries the token or the account.
/// </summary>
[NonParallelizable]
public sealed class TInvestMetricsTests
{
    private readonly List<(string Name, long Value, Dictionary<string, object?> Tags)> _measurements = [];
    private MeterListener _listener = null!;
    private TInvestRig _rig = null!;

    [SetUp]
    public async Task Start()
    {
        _measurements.Clear();
        _rig = await TInvestRig.Start();
        _listener = new MeterListener();
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == TInvestMetrics.MeterName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            lock (_measurements)
            {
                _measurements.Add((instrument.Name, value, tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value)));
            }
        });
        _listener.Start();
    }

    [TearDown]
    public async Task Stop()
    {
        _listener.Dispose();
        await _rig.DisposeAsync();
    }

    // Task 5.6: a call that went, one that was limited and one that failed give one count each, with their outcome.
    [Test]
    public async Task A_call_that_went_a_call_that_was_limited_and_a_call_that_failed_give_one_count_each_with_their_outcome()
    {
        await _rig.Shares.LastPriceAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None);
        _rig.Broker.RateLimited("GetPositions", 30);
        Assert.ThrowsAsync<ExchangePausedException>(() => _rig.Shares.PositionsAsync(TInvestRig.Credentials, CancellationToken.None));
        _rig.Broker.Refuse("GetMaxLots", StatusCode.Unavailable, "");
        Assert.ThrowsAsync<ExchangeUnavailableException>(() => _rig.Shares.MaxShortLotsAsync(TInvestRig.Credentials, TInvestRig.Uid, 300m, CancellationToken.None));

        Assert.That(Requests(), Is.EqualTo(new[]
        {
            ("MarketData", "GetLastPrices", "ok"),
            ("Operations", "GetPositions", "rate_limited"),
            ("Orders", "GetMaxLots", "error")
        }));
        Assert.That(_measurements.Select(measurement => measurement.Value), Is.All.EqualTo(1L));
    }

    [Test]
    public async Task A_call_the_limiter_did_not_let_go_is_counted_as_limited_and_never_reaches_the_broker()
    {
        await using TInvestRig small = await TInvestRig.Start(limits: new TInvestLimits { MarketData = 1 });
        await small.Shares.LastPriceAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None);
        _measurements.Clear();

        Assert.ThrowsAsync<ExchangePausedException>(() => small.Shares.LastPriceAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None));

        Assert.That(Requests(), Is.EqualTo(new[] { ("MarketData", "GetLastPrices", "rate_limited") }));
        Assert.That(small.Broker.CallsOf("GetLastPrices"), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task A_refusal_with_the_decision_of_the_broker_is_counted_as_an_error_and_not_found_of_an_order_as_an_answer()
    {
        _rig.Broker.Refuse("PostOrder", StatusCode.InvalidArgument, "30034");
        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, new BrokerOrder(TInvestRig.Uid, TradeSide.Long, 1, Guid.NewGuid(), false), CancellationToken.None);
        await _rig.Shares.OrderStateAsync(TInvestRig.Credentials, Guid.NewGuid(), TInvestRig.Lot, CancellationToken.None);

        Assert.That(Requests(), Is.EqualTo(new[] { ("Orders", "PostOrder", "error"), ("Orders", "GetOrderState", "ok") }));
    }

    [Test]
    public async Task The_limit_and_the_remainder_of_the_group_are_those_of_the_headers_of_the_broker_and_have_no_token_or_account_tag()
    {
        _rig.Broker.RateLimitHeaders(100, 87);
        await _rig.Shares.LastPriceAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None);

        _listener.RecordObservableInstruments();

        List<(string Name, long Value, Dictionary<string, object?> Tags)> gauges = [.. _measurements.Where(measurement => measurement.Name.StartsWith("tinvest.ratelimit", StringComparison.Ordinal))];
        Assert.That(gauges.Select(gauge => (gauge.Name, gauge.Value, (string?)gauge.Tags["group"])), Is.EquivalentTo(new[] { ("tinvest.ratelimit.limit", 100L, (string?)"MarketData"), ("tinvest.ratelimit.remaining", 87L, "MarketData") }));
        Assert.That(_measurements.SelectMany(measurement => measurement.Tags.Values).Select(value => value?.ToString()), Has.None.Contains(TInvestRig.Token).And.None.Contains(TInvestRig.Account));
        Assert.That(_measurements.SelectMany(measurement => measurement.Tags.Keys).Distinct(), Is.SubsetOf(new[] { "group", "method", "outcome" }));
    }

    [Test]
    public async Task Nothing_is_told_of_the_limit_when_the_broker_sends_no_headers()
    {
        await _rig.Shares.LastPriceAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None);

        _listener.RecordObservableInstruments();

        Assert.That(_measurements.Where(measurement => measurement.Name.StartsWith("tinvest.ratelimit", StringComparison.Ordinal)), Is.Empty);
    }

    private List<(string Group, string Method, string Outcome)> Requests()
    {
        lock (_measurements)
        {
            return [.. _measurements.Where(measurement => measurement.Name == "tinvest.requests").Select(measurement => ((string)measurement.Tags["group"]!, (string)measurement.Tags["method"]!, (string)measurement.Tags["outcome"]!))];
        }
    }
}
