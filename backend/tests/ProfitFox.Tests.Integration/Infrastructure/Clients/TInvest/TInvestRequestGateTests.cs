using System.Diagnostics;

using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Infrastructure.Clients.TInvest;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.TInvest;

/// <summary>
///     Change take-moex-idea-trades, task 5.3 (design.md, decision 15): the limiter of the requests with the time of the
///     test — the window of a minute per token and group, the pause after <c>RESOURCE_EXHAUSTED</c>, no token in its memory.
/// </summary>
[NonParallelizable]
public sealed class TInvestRequestGateTests
{
    private const string Token = "t.token-value-never-shown";

    private static readonly DateTimeOffset Start = new DateTimeOffset(2026, 12, 1, 7, 0, 0, TimeSpan.Zero);

    [Test]
    public void A_call_over_the_budget_does_not_wait_and_names_the_moment_to_repeat()
    {
        var time = new FakeTimeProvider(Start);
        var gate = new TInvestRequestGate(new TInvestLimits { Orders = 3 }, time);
        gate.Enter(Token, TInvestGroup.Orders);
        time.Advance(TimeSpan.FromSeconds(10));
        gate.Enter(Token, TInvestGroup.Orders);
        gate.Enter(Token, TInvestGroup.Orders);

        var clock = Stopwatch.StartNew();
        ExchangePausedException paused = Assert.Throws<ExchangePausedException>(() => gate.Enter(Token, TInvestGroup.Orders))!;

        Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(1)), "the call does not wait for the window");
        Assert.That(paused.RetryAt, Is.EqualTo(Start + TimeSpan.FromMinutes(1)), "the oldest request leaves the window a minute after it was made");
        Assert.That(paused.Group, Is.EqualTo("Orders"));
        Assert.That(paused.Exchange, Is.EqualTo(ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange.TInvest));
    }

    [Test]
    public void The_window_slides_so_the_calls_go_again_a_minute_after_they_were_made()
    {
        var time = new FakeTimeProvider(Start);
        var gate = new TInvestRequestGate(new TInvestLimits { MarketData = 2 }, time);
        gate.Enter(Token, TInvestGroup.MarketData);
        time.Advance(TimeSpan.FromSeconds(30));
        gate.Enter(Token, TInvestGroup.MarketData);
        time.Advance(TimeSpan.FromSeconds(29));
        Assert.Throws<ExchangePausedException>(() => gate.Enter(Token, TInvestGroup.MarketData));

        time.Advance(TimeSpan.FromSeconds(1));
        gate.Enter(Token, TInvestGroup.MarketData);

        Assert.Throws<ExchangePausedException>(() => gate.Enter(Token, TInvestGroup.MarketData), "the second request of the window is still in it");
    }

    [Test]
    public void The_budgets_are_of_a_group_and_of_a_token()
    {
        var time = new FakeTimeProvider(Start);
        var gate = new TInvestRequestGate(new TInvestLimits { Orders = 1, Operations = 1 }, time);
        gate.Enter(Token, TInvestGroup.Orders);

        Assert.DoesNotThrow(() => gate.Enter(Token, TInvestGroup.Operations), "another group has its own budget");
        Assert.DoesNotThrow(() => gate.Enter("t.another-token", TInvestGroup.Orders), "another token has its own budget");
        Assert.Throws<ExchangePausedException>(() => gate.Enter(Token, TInvestGroup.Orders));
    }

    [Test]
    public void The_defaults_are_half_the_budgets_of_v2()
    {
        var limits = new TInvestLimits();

        Assert.That((limits.Of(TInvestGroup.Users), limits.Of(TInvestGroup.MarketData), limits.Of(TInvestGroup.Operations), limits.Of(TInvestGroup.Orders)), Is.EqualTo((25, 50, 50, 25)));
    }

    // Spec «пауза по трейлеру»: the pause is of the seconds the broker named, from one to 3600, and a minute for none.
    [TestCase(600, 600)]
    [TestCase(null, 60)]
    [TestCase(0, 1)]
    [TestCase(-5, 1)]
    [TestCase(99999, 3600)]
    public void A_pause_is_of_the_seconds_of_the_trailer_from_one_to_3600_and_a_minute_without_it(int? reset, int expected)
    {
        var time = new FakeTimeProvider(Start);
        var gate = new TInvestRequestGate(new TInvestLimits(), time);

        DateTimeOffset until = gate.Pause(Token, TInvestGroup.Orders, reset);

        Assert.That(until, Is.EqualTo(Start + TimeSpan.FromSeconds(expected)));
        time.Advance(TimeSpan.FromSeconds(expected - 1));
        Assert.Throws<ExchangePausedException>(() => gate.Enter(Token, TInvestGroup.Orders));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.DoesNotThrow(() => gate.Enter(Token, TInvestGroup.Orders));
    }

    // Spec «Ограничитель запросов»: after RESOURCE_EXHAUSTED with the trailer 600 no call of the group goes for 600 seconds, a
    // call of another group does.
    [Test]
    public async Task After_RESOURCE_EXHAUSTED_with_the_trailer_600_the_calls_of_the_group_do_not_go_for_600_seconds_and_those_of_another_group_do()
    {
        var time = new FakeTimeProvider(Start);
        await using TInvestRig rig = await TInvestRig.Start(time);
        rig.Broker.RateLimited("GetPositions", 600);

        ExchangePausedException first = Assert.ThrowsAsync<ExchangePausedException>(() => rig.Shares.PositionsAsync(TInvestRig.Credentials, CancellationToken.None))!;
        int sent = rig.Broker.CallsOf("GetPositions").Count;
        time.Advance(TimeSpan.FromSeconds(599));
        ExchangePausedException second = Assert.ThrowsAsync<ExchangePausedException>(() => rig.Shares.PositionsAsync(TInvestRig.Credentials, CancellationToken.None))!;
        decimal? price = await rig.Shares.LastPriceAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None);

        Assert.That(first.RetryAt, Is.EqualTo(Start + TimeSpan.FromSeconds(600)));
        Assert.That(second.RetryAt, Is.EqualTo(first.RetryAt));
        Assert.That(first.Group, Is.EqualTo("Operations"));
        Assert.That(rig.Broker.CallsOf("GetPositions"), Has.Count.EqualTo(sent), "the call during the pause did not leave");
        Assert.That(price, Is.EqualTo(300m), "the group of the market data goes on");

        rig.Broker.Positions(0m);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.That(await rig.Shares.PositionsAsync(TInvestRig.Credentials, CancellationToken.None), Is.Empty, "the pause is over");
    }

    [Test]
    public async Task The_limit_without_the_trailer_pauses_the_group_for_a_minute()
    {
        var time = new FakeTimeProvider(Start);
        await using TInvestRig rig = await TInvestRig.Start(time);
        rig.Broker.RateLimited("GetLastPrices", null);

        ExchangePausedException paused = Assert.ThrowsAsync<ExchangePausedException>(() => rig.Shares.LastPriceAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None))!;

        Assert.That(paused.RetryAt, Is.EqualTo(Start + TimeSpan.FromMinutes(1)));
    }

    [Test]
    public async Task A_call_over_the_budget_never_reaches_the_broker()
    {
        var time = new FakeTimeProvider(Start);
        await using TInvestRig rig = await TInvestRig.Start(time, new TInvestLimits { MarketData = 2 });
        await rig.Shares.LastPriceAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None);
        await rig.Shares.LastPriceAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None);

        ExchangePausedException paused = Assert.ThrowsAsync<ExchangePausedException>(() => rig.Shares.LastPriceAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None))!;

        Assert.That(rig.Broker.CallsOf("GetLastPrices"), Has.Count.EqualTo(2));
        Assert.That(paused.RetryAt, Is.EqualTo(Start + TimeSpan.FromMinutes(1)));
    }

    // Spec «токена в памяти ограничителя нет».
    [Test]
    public void The_windows_are_kept_under_the_hash_of_the_token_and_the_token_is_nowhere_in_the_limiter()
    {
        var gate = new TInvestRequestGate(new TInvestLimits(), new FakeTimeProvider(Start));
        gate.Enter(Token, TInvestGroup.Orders);
        gate.Pause(Token, TInvestGroup.Operations, 30);

        Assert.That(gate.Keys, Is.EqualTo(new[] { TInvestRequestGate.KeyOf(Token) }));
        Assert.That(TInvestRequestGate.KeyOf(Token), Has.Length.EqualTo(64).And.Matches("^[0-9A-F]{64}$"));
        object slots = typeof(TInvestRequestGate).GetField("_slots", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(gate)!;
        Assert.That(Strings(slots), Has.None.Contains(Token), "nothing the limiter holds of its windows has the token");
    }

    // Opening a stream is a request of its group (design.md, decision 15).
    [Test]
    public async Task Opening_a_stream_counts_as_a_request_of_its_group()
    {
        var time = new FakeTimeProvider(Start);
        await using TInvestRig rig = await TInvestRig.Start(time, new TInvestLimits { Orders = 1 });
        await using IExchangeSubscription stream = await rig.AccountStream.OpenAsync(_ => Task.FromResult<ExchangeCredentials?>(TInvestRig.Credentials), _ => { }, _ => { }, CancellationToken.None);
        await TInvestRig.Until("the stream of the orders open", () => rig.Broker.OpenStreams == 2);

        ExchangePausedException paused = Assert.ThrowsAsync<ExchangePausedException>(() => rig.Shares.MaxShortLotsAsync(TInvestRig.Credentials, TInvestRig.Uid, 300m, CancellationToken.None))!;

        Assert.That(paused.Group, Is.EqualTo("Orders"));
        Assert.That(rig.Broker.CallsOf("GetMaxLots"), Is.Empty);
    }

    // Every string the object holds, reached through its fields.
    private static List<string> Strings(object root)
    {
        var strings = new List<string>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<object>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            object current = queue.Dequeue();
            if (current is string text)
            {
                strings.Add(text);
                continue;
            }

            if (current.GetType().IsPrimitive || current.GetType().IsEnum || current is Delegate || !seen.Add(current))
            {
                continue;
            }

            if (current is System.Collections.IEnumerable items)
            {
                foreach (object? item in items)
                {
                    if (item is not null)
                    {
                        queue.Enqueue(item);
                    }
                }
            }

            foreach (System.Reflection.FieldInfo field in current.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
            {
                if (field.GetValue(current) is { } value)
                {
                    queue.Enqueue(value);
                }
            }
        }

        return strings;
    }
}
