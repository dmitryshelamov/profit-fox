using System.Diagnostics.Metrics;

using Grpc.Core;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Infrastructure.Clients.TInvest;

using Tinkoff.InvestApi.V1;

using StreamOrder = Tinkoff.InvestApi.V1.OrderStateStreamResponse.Types.OrderState;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.TInvest;

/// <summary>
///     Change take-moex-idea-trades, task 6.1 (design.md, decision 11): the streams of an account over the fake T-Invest — the
///     three messages the handler takes, the ping of 30 seconds in the request, the silence of 90 seconds, the openings again
///     after 1, 2, 5, 10 and then every 30 seconds with the token asked for anew at each, the states <c>Lost</c>,
///     <c>Restored</c> and <c>Closed</c>, and an exception of the handler that breaks the stream and does not end the loop. The
///     time is the fake time of the test; spec «Закрытие стоп-заявкой по потоку», «Исполнение брокера пришло дважды», «Сообщение
///     потока не разобрано», «Поток рвётся ночью».
/// </summary>
[NonParallelizable]
public sealed class TInvestAccountStreamTests
{
    private const string Other = "t.other-token-never-shown";

    // 10:00 at Moscow, a day of the session.
    private static readonly DateTimeOffset Day = new DateTimeOffset(2026, 12, 1, 7, 0, 0, TimeSpan.Zero);

    private FakeTimeProvider _time = null!;
    private TInvestRig _rig = null!;
    private List<ExchangeMessage> _messages = null!;
    private List<ExchangeStreamState> _states = null!;

    [SetUp]
    public async Task Start()
    {
        await Start(Day);
    }

    [TearDown]
    public async Task Stop()
    {
        await _rig.DisposeAsync();
        Assert.That(_rig.Log.Entries.Select(entry => entry.Message), Has.None.Contains(TInvestRig.Token).And.None.Contains(Other).And.None.Contains(Tests.Integration.Exchange.FakeTInvest.BrokerText));
    }

    private async Task Start(DateTimeOffset at)
    {
        _time = new FakeTimeProvider(at);
        _rig = await TInvestRig.Start(_time);
        _messages = [];
        _states = [];
    }

    private async Task<IExchangeSubscription> Open(Func<CancellationToken, Task<ExchangeCredentials?>>? credentials = null, Action<ExchangeMessage>? onMessage = null)
    {
        IExchangeSubscription stream = await _rig.AccountStream.OpenAsync(
            credentials ?? (_ => Task.FromResult<ExchangeCredentials?>(TInvestRig.Credentials)),
            onMessage ?? (message =>
            {
                lock (_messages)
                {
                    _messages.Add(message);
                }
            }),
            state =>
            {
                lock (_states)
                {
                    _states.Add(state);
                }
            },
            CancellationToken.None);
        await TInvestRig.Until("both streams open", () => _rig.Broker.OpenStreams == 2);
        return stream;
    }

    private List<ExchangeMessage> Messages()
    {
        lock (_messages)
        {
            return [.. _messages];
        }
    }

    private List<ExchangeStreamState> States()
    {
        lock (_states)
        {
            return [.. _states];
        }
    }

    private int Opens()
    {
        return _rig.Broker.CallsOf("OrderStateStream").Count;
    }

    // Task 6.1: «запрос потока несёт пинг 30 с».
    [Test]
    public async Task The_request_of_each_stream_carries_the_ping_of_30_seconds_the_account_and_the_first_snapshot()
    {
        await using IExchangeSubscription stream = await Open();

        var orders = (OrderStateStreamRequest)_rig.Broker.CallsOf("OrderStateStream").Single().Request;
        var positions = (PositionsStreamRequest)_rig.Broker.CallsOf("PositionsStream").Single().Request;
        Assert.That((orders.PingDelayMillis, orders.Accounts.ToArray()), Is.EqualTo((30_000, new[] { TInvestRig.Account })));
        Assert.That((positions.PingSettings.PingDelayMs, positions.Accounts.ToArray(), positions.WithInitialPositions), Is.EqualTo((30_000, new[] { TInvestRig.Account }, true)));
        Assert.That(_rig.Broker.CallsOf("OrderStateStream").Single().Headers["authorization"], Is.EqualTo($"Bearer {TInvestRig.Token}"));
        Assert.That(_rig.Broker.CallsOf("PositionsStream").Single().Deadline, Is.EqualTo(DateTime.MaxValue), "a stream has no deadline");
    }

    [Test]
    public async Task The_first_snapshot_of_the_positions_comes_to_the_handler_as_positions_in_shares()
    {
        _rig.Broker.Security(TInvestRig.Account, TInvestRig.Uid, 20, 10);

        await using IExchangeSubscription stream = await Open();

        await TInvestRig.Until("the snapshot", () => Messages().Count == 1);
        Assert.That(Messages().Single(), Is.EqualTo(new ExchangePosition(TInvestRig.Uid, TradeSide.Long, 30m, null, null, null, 1m, true, null, null)));
        Assert.That(States(), Is.Empty, "the first opening tells no state");
    }

    // Spec «Закрытие стоп-заявкой по потоку».
    [Test]
    public async Task A_stop_order_that_goes_off_reaches_the_handler_as_an_order_a_fill_in_shares_and_an_empty_position()
    {
        _rig.Broker.Security(TInvestRig.Account, TInvestRig.Uid, 30);
        ExchangeAnswer stop = await _rig.Shares.PostStopOrderAsync(TInvestRig.Credentials, new BrokerStopOrderRequest(TInvestRig.Uid, BrokerStopKind.StopLoss, TradeSide.Short, 3, 298m, Guid.NewGuid(), false), CancellationToken.None);
        await using IExchangeSubscription stream = await Open();
        await TInvestRig.Until("the snapshot", () => Messages().Count == 1);

        _rig.Broker.TriggerStop(TInvestRig.Account, stop.OrderId!);

        await TInvestRig.Until("the closing", () => Messages().OfType<ExchangePosition>().Any(position => position.Side is null));
        string orderId = _rig.Broker.OrdersOf(TInvestRig.Account).Single().OrderId;
        ExchangeFill fill = Messages().OfType<ExchangeFill>().Single();
        Assert.That(Messages().OfType<ExchangeOrderUpdate>().Select(update => (update.OrderId, update.State, update.Filled, update.OrderLinkId)), Is.EqualTo(new[]
        {
            (orderId, ExchangeOrderState.New, 0m, (string?)null),
            (orderId, ExchangeOrderState.Filled, 30m, null)
        }));
        Assert.That((fill.Symbol, fill.Side, fill.Quantity, fill.Price, fill.Type, fill.Fee, fill.OrderLinkId), Is.EqualTo((TInvestRig.Uid, TradeSide.Short, 30m, 300m, ExchangeFillType.Trade, 0m, (string?)null)), "the trade of the stream is in shares and is not multiplied by the lot");
        Assert.That(fill.ExecId, Does.StartWith($"ti:{orderId}:"));
        Assert.That(Messages().OfType<ExchangePosition>().Last(), Is.EqualTo(ExchangePosition.Empty(TInvestRig.Uid)));
    }

    // Spec «Исполнение брокера пришло дважды»: one execution has one key whether it came by the stream or by the read.
    [Test]
    public async Task One_execution_has_the_same_key_and_the_same_shares_by_the_stream_and_by_the_read_of_the_order()
    {
        await using IExchangeSubscription stream = await Open();
        var request = Guid.NewGuid();
        _rig.Broker.TradesPerOrder = 2;

        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, new BrokerOrder(TInvestRig.Uid, TradeSide.Long, 3, request, false), CancellationToken.None);
        await TInvestRig.Until("the fills", () => Messages().OfType<ExchangeFill>().Count() == 2);
        BrokerOrderState? read = await _rig.Shares.OrderStateAsync(TInvestRig.Credentials, request, TInvestRig.Lot, CancellationToken.None);

        var streamed = Messages().OfType<ExchangeFill>().ToList();
        Assert.That(streamed.Select(fill => (fill.ExecId, fill.Quantity, fill.OrderLinkId)), Is.EqualTo(read!.Fills.Select(fill => (fill.ExecId, fill.Quantity, fill.OrderLinkId))));
        Assert.That(streamed.Sum(fill => fill.Quantity), Is.EqualTo(read.Update.Filled).And.EqualTo(30m));
    }

    [Test]
    public async Task The_fills_of_the_stream_and_of_the_read_have_different_keys_when_the_broker_numbers_the_trades_differently()
    {
        await using IExchangeSubscription stream = await Open();
        var request = Guid.NewGuid();
        _rig.Broker.DifferentTradeIds = true;

        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, new BrokerOrder(TInvestRig.Uid, TradeSide.Long, 3, request, false), CancellationToken.None);
        await TInvestRig.Until("the fill", () => Messages().OfType<ExchangeFill>().Any());
        BrokerOrderState? read = await _rig.Shares.OrderStateAsync(TInvestRig.Credentials, request, TInvestRig.Lot, CancellationToken.None);

        Assert.That(Messages().OfType<ExchangeFill>().Single().ExecId, Is.Not.EqualTo(read!.Fills.Single().ExecId));
        Assert.That(Messages().OfType<ExchangeFill>().Single().Quantity, Is.EqualTo(read.Fills.Single().Quantity), "the shares are the same, which the sum of the handler checks");
    }

    [Test]
    public async Task An_order_of_the_stream_carries_the_key_of_its_request_as_the_bench_wrote_it()
    {
        await using IExchangeSubscription stream = await Open();
        var request = Guid.NewGuid();

        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, new BrokerOrder(TInvestRig.Uid, TradeSide.Long, 1, request, false), CancellationToken.None);

        await TInvestRig.Until("the order", () => Messages().OfType<ExchangeOrderUpdate>().Count() == 2);
        Assert.That(Messages().OfType<ExchangeOrderUpdate>().Select(update => update.OrderLinkId), Is.All.EqualTo(request.ToString()));
    }

    [Test]
    public async Task An_order_the_broker_marks_as_the_forced_close_comes_with_fills_of_the_kind_margin_call()
    {
        _rig.Broker.Security(TInvestRig.Account, TInvestRig.Uid, -30);
        await using IExchangeSubscription stream = await Open();
        await TInvestRig.Until("the snapshot", () => Messages().Count == 1);

        _rig.Broker.MarginCall(TInvestRig.Account, TInvestRig.Uid);

        await TInvestRig.Until("the fill", () => Messages().OfType<ExchangeFill>().Any());
        ExchangeFill fill = Messages().OfType<ExchangeFill>().Single();
        Assert.That((fill.Type, fill.Side, fill.Quantity), Is.EqualTo((ExchangeFillType.MarginCall, TradeSide.Long, 30m)), "the short bought back");
    }

    // Spec «Сообщение потока не разобрано».
    [Test]
    public async Task A_message_the_bench_cannot_tell_is_not_skipped_silently_the_caller_is_told_to_read_the_account_and_the_stream_stays_open()
    {
        await using IExchangeSubscription stream = await Open();

        _rig.Broker.Say(TInvestRig.Account, new OrderStateStreamResponse { OrderState = new StreamOrder { OrderId = "order-without-a-share" } });
        await TInvestRig.Until("the state", () => States().Count == 1);
        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, new BrokerOrder(TInvestRig.Uid, TradeSide.Long, 1, Guid.NewGuid(), false), CancellationToken.None);

        await TInvestRig.Until("the next message", () => Messages().OfType<ExchangeFill>().Any());
        Assert.That(States(), Is.EqualTo(new[] { ExchangeStreamState.Restored }));
        Assert.That(_rig.Broker.StreamsOpened, Is.EqualTo(2), "the stream is not opened again");
        Assert.That(_rig.Log.Entries.Select(entry => entry.Level), Does.Contain(LogLevel.Warning));
    }

    // Spec «Поток рвётся ночью»: at 02:00 at Moscow.
    [Test]
    public async Task A_stream_that_breaks_at_night_is_opened_again_in_a_second_and_the_break_is_information_and_no_warning()
    {
        await _rig.DisposeAsync();
        await Start(new DateTimeOffset(2026, 11, 30, 23, 0, 0, TimeSpan.Zero));
        _rig.Broker.Security(TInvestRig.Account, TInvestRig.Uid, 30);
        await using IExchangeSubscription stream = await Open();
        await TInvestRig.Until("the snapshot", () => Messages().Count == 1);

        _rig.Broker.BreakStreams(StatusCode.Unavailable);
        await TInvestRig.Until("lost", () => States().Count == 1);
        TimeSpan moved = await _rig.AdvanceUntil(() => States().Count == 2, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5));

        Assert.That(States(), Is.EqualTo(new[] { ExchangeStreamState.Lost, ExchangeStreamState.Restored }));
        Assert.That(moved, Is.InRange(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)));
        Assert.That(Messages().OfType<ExchangePosition>().Count(), Is.EqualTo(2), "the first snapshot comes again with the stream");
        Assert.That(_rig.Log.Entries.Where(entry => entry.Message.Contains("broke")).Select(entry => entry.Level), Has.All.EqualTo(LogLevel.Information));
        Assert.That(_rig.Log.Entries.Select(entry => entry.Level), Has.None.EqualTo(LogLevel.Warning));
    }

    [Test]
    public async Task A_stream_that_breaks_by_day_is_a_warning()
    {
        await using IExchangeSubscription stream = await Open();

        _rig.Broker.BreakStreams(StatusCode.Unavailable);
        await TInvestRig.Until("lost", () => States().Count == 1);

        Assert.That(_rig.Log.Entries.Where(entry => entry.Message.Contains("broke")).Select(entry => entry.Level), Has.All.EqualTo(LogLevel.Warning));
        Assert.That(_rig.Log.Entries.Where(entry => entry.Message.Contains("broke")).Select(entry => entry.Message), Has.All.Contain("Unavailable").And.None.Contain(TInvestRig.Token));
    }

    // Task 6.1: «обработчик бросил исключение — поток открыт заново, цикл жив».
    [Test]
    public async Task A_handler_that_throws_breaks_the_stream_which_is_opened_again_and_the_loop_lives()
    {
        int thrown = 0;
        await using IExchangeSubscription stream = await Open(onMessage: message =>
        {
            if (message is ExchangePosition { Size: 30m } && Interlocked.Increment(ref thrown) == 1)
            {
                throw new InvalidOperationException("the handler failed");
            }

            lock (_messages)
            {
                _messages.Add(message);
            }
        });

        _rig.Broker.Hold(TInvestRig.Account, TInvestRig.Uid, 30);
        await TInvestRig.Until("lost", () => States().Count == 1);
        await _rig.AdvanceUntil(() => States().Count == 2, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5));

        await TInvestRig.Until("the snapshot after the new opening", () => Messages().OfType<ExchangePosition>().Any(position => position.Size == 30m));
        Assert.That(States(), Is.EqualTo(new[] { ExchangeStreamState.Lost, ExchangeStreamState.Restored }));
        Assert.That(_rig.Broker.StreamsOpened, Is.EqualTo(4), "both calls opened again");
        _rig.Broker.Hold(TInvestRig.Account, TInvestRig.Uid, 0);
        await TInvestRig.Until("the loop goes on", () => Messages().OfType<ExchangePosition>().Any(position => position.Side is null));
    }

    [Test]
    public async Task A_stream_that_ends_by_itself_is_lost_and_opened_again()
    {
        await using IExchangeSubscription stream = await Open();

        _rig.Broker.BreakStreams();
        await TInvestRig.Until("lost", () => States().Count == 1);
        await _rig.AdvanceUntil(() => States().Count == 2, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5));

        Assert.That(States(), Is.EqualTo(new[] { ExchangeStreamState.Lost, ExchangeStreamState.Restored }));
    }

    [Test]
    public async Task A_stream_that_is_silent_for_90_seconds_is_lost_and_the_pings_of_the_broker_keep_it_alive()
    {
        await using IExchangeSubscription stream = await Open();

        _time.Advance(TimeSpan.FromSeconds(60));
        _rig.Broker.Ping();
        await Task.Delay(300);
        _time.Advance(TimeSpan.FromSeconds(60));
        await Task.Delay(300);
        Assert.That(States(), Is.Empty, "120 seconds since the opening, 60 since the ping");

        _time.Advance(TimeSpan.FromSeconds(29));
        await Task.Delay(300);
        Assert.That(States(), Is.Empty, "89 seconds since the ping");
        _time.Advance(TimeSpan.FromSeconds(1));
        await TInvestRig.Until("lost", () => States().Count == 1);

        Assert.That(States(), Is.EqualTo(new[] { ExchangeStreamState.Lost }));
        Assert.That(_rig.Log.Entries.Select(entry => entry.Message), Has.Some.Contain("silent for 90 seconds"));
    }

    // Task 6.1: «повторное открытие 1, 2, 5, 10, 30 с».
    [Test]
    public async Task A_stream_the_broker_does_not_open_is_tried_again_after_1_2_5_10_and_then_every_30_seconds()
    {
        _rig.Broker.RefuseNext("OrderStateStream", StatusCode.Unavailable, "", 6);
        await using IExchangeSubscription stream = await _rig.AccountStream.OpenAsync(_ => Task.FromResult<ExchangeCredentials?>(TInvestRig.Credentials), message => _messages.Add(message), state => _states.Add(state), CancellationToken.None);
        await TInvestRig.Until("the first try", () => Opens() == 1 && States().Count == 1);

        var waited = new List<TimeSpan>();
        for (int next = 2; next <= 7; next++)
        {
            int target = next;
            waited.Add(await _rig.AdvanceUntil(() => Opens() == target, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(40)));
            await Task.Delay(50);
        }

        Assert.That(waited.Select(wait => Math.Round(wait.TotalSeconds)), Is.EqualTo(new[] { 1.0, 2.0, 5.0, 10.0, 30.0, 30.0 }).Within(1));
        await TInvestRig.Until("restored", () => States().Count == 2);
        Assert.That(States(), Is.EqualTo(new[] { ExchangeStreamState.Lost, ExchangeStreamState.Restored }), "one Lost for all the tries");
    }

    // Task 6.1: «токен читается при каждом открытии».
    [Test]
    public async Task The_token_is_asked_for_at_each_opening_and_not_once()
    {
        var asked = new List<string>();
        await using IExchangeSubscription stream = await Open(_ =>
        {
            asked.Add(asked.Count == 0 ? TInvestRig.Token : Other);
            return Task.FromResult<ExchangeCredentials?>(ExchangeCredentials.TInvest(asked.Last(), TInvestRig.Account));
        });

        _rig.Broker.BreakStreams(StatusCode.Unavailable);
        await TInvestRig.Until("lost", () => States().Count == 1);
        await _rig.AdvanceUntil(() => States().Count == 2, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5));

        Assert.That(asked, Is.EqualTo(new[] { TInvestRig.Token, Other }));
        Assert.That(_rig.Broker.CallsOf("OrderStateStream").Select(call => call.Headers["authorization"]), Is.EqualTo(new[] { $"Bearer {TInvestRig.Token}", $"Bearer {Other}" }));
        Assert.That(_rig.Broker.CallsOf("PositionsStream").Select(call => call.Headers["authorization"]), Is.EqualTo(new[] { $"Bearer {TInvestRig.Token}", $"Bearer {Other}" }));
    }

    [Test]
    public async Task A_token_the_broker_does_not_take_is_a_break_and_the_next_opening_asks_for_another_one()
    {
        _rig.Broker.RejectToken(TInvestRig.Token);
        var asked = 0;
        await using IExchangeSubscription stream = await _rig.AccountStream.OpenAsync(
            _ => Task.FromResult<ExchangeCredentials?>(ExchangeCredentials.TInvest(Interlocked.Increment(ref asked) == 1 ? TInvestRig.Token : Other, TInvestRig.Account)),
            message => _messages.Add(message),
            state => _states.Add(state),
            CancellationToken.None);

        await TInvestRig.Until("lost", () => States().Count == 1);
        await _rig.AdvanceUntil(() => States().Count == 2, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5));

        Assert.That(States(), Is.EqualTo(new[] { ExchangeStreamState.Lost, ExchangeStreamState.Restored }));
        Assert.That(_rig.Log.Entries.Select(entry => entry.Message), Has.Some.Contain("Unauthenticated, code 40003"));
    }

    // The state «Closed» (design.md, decision 11): nobody gives a token any more.
    [Test]
    public async Task When_nobody_gives_a_token_any_more_the_stream_is_closed_for_good()
    {
        int asked = 0;
        await using IExchangeSubscription stream = await Open(_ => Task.FromResult(Interlocked.Increment(ref asked) == 1 ? TInvestRig.Credentials : null));

        _rig.Broker.BreakStreams(StatusCode.Unavailable);
        await TInvestRig.Until("lost", () => States().Count == 1);
        await _rig.AdvanceUntil(() => States().Count == 2, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5));
        _time.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(200);

        Assert.That(States(), Is.EqualTo(new[] { ExchangeStreamState.Lost, ExchangeStreamState.Closed }));
        Assert.That(asked, Is.EqualTo(2), "the loop ended");
        Assert.That(_rig.Broker.StreamsOpened, Is.EqualTo(2));
    }

    [Test]
    public async Task Disposing_of_the_subscription_closes_the_streams_and_tells_no_state()
    {
        IExchangeSubscription stream = await Open();

        await stream.DisposeAsync();

        await TInvestRig.Until("the streams closed", () => _rig.Broker.OpenStreams == 0);
        _time.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(200);
        Assert.That(States(), Is.Empty);
        Assert.That(_rig.Broker.StreamsOpened, Is.EqualTo(2), "not opened again");
    }

    [Test]
    public async Task A_stream_the_broker_limits_waits_for_the_reset_and_does_not_call_before_it()
    {
        _rig.Broker.RateLimited("OrderStateStream", 100);
        await using IExchangeSubscription stream = await _rig.AccountStream.OpenAsync(_ => Task.FromResult<ExchangeCredentials?>(TInvestRig.Credentials), message => _messages.Add(message), state => _states.Add(state), CancellationToken.None);
        await TInvestRig.Until("the first try", () => Opens() == 1 && States().Count == 1);

        _time.Advance(TimeSpan.FromSeconds(50));
        await Task.Delay(300);
        Assert.That(Opens(), Is.EqualTo(1), "the group of the orders is paused: no call leaves");
        _time.Advance(TimeSpan.FromSeconds(60));
        await TInvestRig.Until("the next try after the pause", () => Opens() == 2);

        Assert.That(States(), Is.EqualTo(new[] { ExchangeStreamState.Lost }));
    }

    [Test]
    public async Task Opening_the_streams_and_losing_them_is_counted_by_the_outcome()
    {
        var counts = new List<(string Group, string Method, string Outcome)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == TInvestMetrics.MeterName && instrument.Name == "tinvest.requests")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            Dictionary<string, object?> map = tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value);
            lock (counts)
            {
                counts.Add(((string)map["group"]!, (string)map["method"]!, (string)map["outcome"]!));
            }
        });
        listener.Start();
        await using IExchangeSubscription stream = await Open();
        await TInvestRig.Until("both counted open", () =>
        {
            lock (counts)
            {
                return counts.Count(count => count.Outcome == "ok" && count.Method.EndsWith("Stream", StringComparison.Ordinal)) >= 2;
            }
        });

        _rig.Broker.BreakStreams(StatusCode.Unavailable);
        await TInvestRig.Until("lost counted", () =>
        {
            lock (counts)
            {
                return counts.Any(count => count.Outcome == "lost");
            }
        });

        lock (counts)
        {
            Assert.That(counts, Does.Contain(("Orders", "OrderStateStream", "ok")).And.Contain(("Operations", "PositionsStream", "ok")));
            Assert.That(counts.Where(count => count.Outcome == "lost").Select(count => count.Method).Distinct(), Is.SubsetOf(new[] { "OrderStateStream", "PositionsStream" }));
        }
    }

    [Test]
    public async Task A_stream_without_an_account_in_the_credentials_is_a_break_and_never_a_call()
    {
        await using IExchangeSubscription stream = await _rig.AccountStream.OpenAsync(_ => Task.FromResult<ExchangeCredentials?>(new ExchangeCredentials("", TInvestRig.Token)), message => _messages.Add(message), state => _states.Add(state), CancellationToken.None);

        await TInvestRig.Until("lost", () => States().Count == 1);

        Assert.That(_rig.Broker.Calls, Is.Empty);
        Assert.That(ExchangeCredentials.TInvest(TInvestRig.Token, TInvestRig.Account).ToString(), Does.Not.Contain(TInvestRig.Token));
    }
}
