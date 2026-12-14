using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Infrastructure.Clients.TInvest;
using ProfitFox.Tests.Integration.Exchange;
using ProfitFox.Tests.Integration.Worker;
using ProfitFox.Tests.Shared.Logging;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.TInvest;

/// <summary>
///     The adapter of the trades on the shares over the fake T-Invest (change take-moex-idea-trades, tasks 5 and 6): the
///     channel, the limiter, the metrics, the wrapper of the calls, the broker and the two streams, with the time of the test.
///     The share <see cref="Uid" /> of lot 10 is known to the broker at 300 roubles, and the account <see cref="Account" /> is
///     known to its token <see cref="Token" />.
/// </summary>
internal sealed class TInvestRig : IAsyncDisposable
{
    public const string Token = "t.token-value-never-shown";
    public const string Account = "2000123456";
    public const string Uid = "uid-sber";
    public const int Lot = 10;

    private TInvestRig(FakeTInvest broker, TimeProvider time, ListLogger log, TInvestChannel channel, TInvestRequestGate gate, TInvestMetrics metrics, TInvestCall call, TInvestClients clients, TInvestShareBroker shares, TInvestStreamLoop streams)
    {
        Broker = broker;
        Time = time;
        Log = log;
        Channel = channel;
        Gate = gate;
        Metrics = metrics;
        Call = call;
        Clients = clients;
        Shares = shares;
        Streams = streams;
        AccountStream = new TInvestAccountStream(clients, streams, new ListLogger<TInvestAccountStream>(log));
        PriceStream = new TInvestPriceStream(clients, streams, new ListLogger<TInvestPriceStream>(log));
    }

    public FakeTInvest Broker { get; }

    public TimeProvider Time { get; }

    public ListLogger Log { get; }

    public TInvestChannel Channel { get; }

    public TInvestRequestGate Gate { get; }

    public TInvestMetrics Metrics { get; }

    public TInvestCall Call { get; }

    public TInvestClients Clients { get; }

    public TInvestShareBroker Shares { get; }

    public TInvestStreamLoop Streams { get; }

    public TInvestAccountStream AccountStream { get; }

    public TInvestPriceStream PriceStream { get; }

    public static ExchangeCredentials Credentials => ExchangeCredentials.TInvest(Token, Account);

    public static async Task<TInvestRig> Start(TimeProvider? time = null, TInvestLimits? limits = null, TimeSpan? callTimeout = null, TInvestTrading? trading = null)
    {
        FakeTInvest broker = await FakeTInvest.Start();
        broker.Share(Uid, "SBER", Lot, 300m);
        TimeProvider clock = time ?? TimeProvider.System;
        var log = new ListLogger();
        var settings = new TInvestSettings { Endpoint = broker.Endpoint, AppName = "profit-fox-test", CallTimeout = callTimeout ?? TimeSpan.FromSeconds(5) };
        var channel = TInvestChannel.Open(settings, new TInvestCertificates([TestCertificates.Instance.Root]));
        var gate = new TInvestRequestGate(limits ?? new TInvestLimits(), clock);
        var metrics = new TInvestMetrics();
        var call = new TInvestCall(settings, gate, metrics, new ListLogger<TInvestCall>(log));
        var clients = new TInvestClients(channel);
        var shares = new TInvestShareBroker(clients, call, trading ?? new TInvestTrading(), clock);
        var streams = new TInvestStreamLoop(call, gate, metrics, clock, new ListLogger<TInvestStreamLoop>(log));
        return new TInvestRig(broker, clock, log, channel, gate, metrics, call, clients, shares, streams);
    }

    /// <summary>
    ///     The fake time of the rig, when it was started with one.
    /// </summary>
    public FakeTimeProvider Fake => (FakeTimeProvider)Time;

    /// <summary>
    ///     Moves the fake time on by <paramref name="step" /> at a time, letting the real work of the streams go in between,
    ///     until the condition holds. The moves are in steps, since a timer the loop sets after a break may not be set yet when a
    ///     test begins to move the time.
    /// </summary>
    /// <returns>How far the time moved.</returns>
    public async Task<TimeSpan> AdvanceUntil(Func<bool> condition, TimeSpan step, TimeSpan limit)
    {
        TimeSpan moved = TimeSpan.Zero;
        await Task.Delay(50);
        while (!condition())
        {
            Assert.That(moved, Is.LessThan(limit), "the condition did not hold within the time given");
            Fake.Advance(step);
            moved += step;
            await Task.Delay(15);
        }

        return moved;
    }

    public static Task Until(string what, Func<bool> condition)
    {
        return Poll.Until(what, () => Task.FromResult(condition()), TimeSpan.FromSeconds(10));
    }

    public async ValueTask DisposeAsync()
    {
        Channel.Dispose();
        Metrics.Dispose();
        await Broker.DisposeAsync();
    }
}
