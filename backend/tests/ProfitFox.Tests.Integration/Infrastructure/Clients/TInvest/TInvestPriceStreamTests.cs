using Grpc.Core;

using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Infrastructure.Clients.TInvest;

using Tinkoff.InvestApi.V1;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.TInvest;

/// <summary>
///     Change take-moex-idea-trades, task 6.2 (design.md, decision 11): the last prices of the shares of the open trades over
///     the fake T-Invest, by the token of the account the caller names at each opening — the price reaches the handler, a break
///     is told as <c>Lost</c> so that the caller reads the prices by a request, and an account that has no trades left or whose
///     token is refused gives way to another.
/// </summary>
[NonParallelizable]
public sealed class TInvestPriceStreamTests
{
    private const string Other = "t.other-token-never-shown";
    private const string OtherAccount = "2000654321";

    private static readonly DateTimeOffset Day = new DateTimeOffset(2026, 12, 1, 7, 0, 0, TimeSpan.Zero);

    private FakeTimeProvider _time = null!;
    private TInvestRig _rig = null!;
    private List<ExchangeTicker> _tickers = null!;
    private List<ExchangeStreamState> _states = null!;

    [SetUp]
    public async Task Start()
    {
        _time = new FakeTimeProvider(Day);
        _rig = await TInvestRig.Start(_time);
        _tickers = [];
        _states = [];
    }

    [TearDown]
    public async Task Stop()
    {
        await _rig.DisposeAsync();
        Assert.That(_rig.Log.Entries.Select(entry => entry.Message), Has.None.Contains(TInvestRig.Token).And.None.Contains(Other));
    }

    private async Task<IExchangeSubscription> Open(Func<CancellationToken, Task<ExchangeCredentials?>>? credentials = null, params string[] uids)
    {
        IExchangeSubscription stream = await _rig.PriceStream.OpenAsync(
            credentials ?? (_ => Task.FromResult<ExchangeCredentials?>(TInvestRig.Credentials)),
            uids.Length == 0 ? [TInvestRig.Uid] : uids,
            ticker =>
            {
                lock (_tickers)
                {
                    _tickers.Add(ticker);
                }
            },
            state =>
            {
                lock (_states)
                {
                    _states.Add(state);
                }
            },
            CancellationToken.None);
        await TInvestRig.Until("the stream open", () => _rig.Broker.OpenStreams == 1);
        return stream;
    }

    private List<ExchangeTicker> Tickers()
    {
        lock (_tickers)
        {
            return [.. _tickers];
        }
    }

    private List<ExchangeStreamState> States()
    {
        lock (_states)
        {
            return [.. _states];
        }
    }

    [Test]
    public async Task The_request_asks_for_the_last_price_of_the_shares_with_the_ping_of_30_seconds()
    {
        await using IExchangeSubscription stream = await Open(null, TInvestRig.Uid, "uid-gazp");

        var request = (MarketDataServerSideStreamRequest)_rig.Broker.CallsOf("MarketDataServerSideStream").Single().Request;
        Assert.That(request.SubscribeLastPriceRequest.SubscriptionAction, Is.EqualTo(SubscriptionAction.Subscribe));
        Assert.That(request.SubscribeLastPriceRequest.Instruments.Select(instrument => instrument.InstrumentId), Is.EqualTo(new[] { TInvestRig.Uid, "uid-gazp" }));
        Assert.That(request.PingSettings.PingDelayMs, Is.EqualTo(30_000));
    }

    // Task 6.2: «цена приходит обработчику».
    [Test]
    public async Task A_price_of_the_broker_reaches_the_handler_as_a_ticker_of_the_share_with_its_last_price()
    {
        await using IExchangeSubscription stream = await Open();

        _rig.Broker.SetPrice(TInvestRig.Uid, 301.25m);

        await TInvestRig.Until("the price", () => Tickers().Count == 1);
        Assert.That(Tickers().Single(), Is.EqualTo(new ExchangeTicker(TInvestRig.Uid, null, 301.25m)));
        Assert.That(States(), Is.Empty);
    }

    [Test]
    public async Task A_price_of_a_share_that_was_not_asked_for_does_not_come()
    {
        _rig.Broker.Share("uid-gazp", "GAZP", 10, 150m);
        await using IExchangeSubscription stream = await Open();

        _rig.Broker.SetPrice("uid-gazp", 151m);
        _rig.Broker.SetPrice(TInvestRig.Uid, 302m);

        await TInvestRig.Until("the price", () => Tickers().Count == 1);
        Assert.That(Tickers().Single().Symbol, Is.EqualTo(TInvestRig.Uid));
    }

    // Task 6.2: «при обрыве цены читаются запросом»: the caller is told, and the stream is opened again.
    [Test]
    public async Task A_break_is_told_as_lost_so_that_the_prices_are_read_by_a_request_and_the_stream_comes_back()
    {
        await using IExchangeSubscription stream = await Open();

        _rig.Broker.BreakStreams(StatusCode.Unavailable);
        await TInvestRig.Until("lost", () => States().Count == 1);
        string read = $"{await _rig.Shares.LastPriceAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None):0.##}";
        await _rig.AdvanceUntil(() => States().Count == 2, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5));
        _rig.Broker.SetPrice(TInvestRig.Uid, 303m);

        await TInvestRig.Until("the price after the return", () => Tickers().Count == 1);
        Assert.That(read, Is.EqualTo("300"), "the price by a request while the stream is lost");
        Assert.That(States(), Is.EqualTo(new[] { ExchangeStreamState.Lost, ExchangeStreamState.Restored }));
    }

    [Test]
    public async Task A_stream_silent_for_90_seconds_is_lost()
    {
        await using IExchangeSubscription stream = await Open();

        _time.Advance(TimeSpan.FromSeconds(89));
        await Task.Delay(300);
        Assert.That(States(), Is.Empty);
        _time.Advance(TimeSpan.FromSeconds(1));

        await TInvestRig.Until("lost", () => States().Count == 1);
    }

    // Task 6.2: the account whose token opened the stream closed its last trade, or its token is refused — another is asked.
    [Test]
    public async Task A_token_the_broker_refuses_gives_way_to_the_token_of_another_account_at_the_next_opening()
    {
        _rig.Broker.RejectToken(TInvestRig.Token);
        int asked = 0;
        await using IExchangeSubscription stream = await _rig.PriceStream.OpenAsync(
            _ => Task.FromResult<ExchangeCredentials?>(Interlocked.Increment(ref asked) == 1 ? TInvestRig.Credentials : ExchangeCredentials.TInvest(Other, OtherAccount)),
            [TInvestRig.Uid],
            ticker => _tickers.Add(ticker),
            state => _states.Add(state),
            CancellationToken.None);

        await TInvestRig.Until("lost", () => States().Count == 1);
        await _rig.AdvanceUntil(() => States().Count == 2, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5));
        _rig.Broker.SetPrice(TInvestRig.Uid, 304m);

        await TInvestRig.Until("the price", () => Tickers().Count == 1);
        Assert.That(_rig.Broker.CallsOf("MarketDataServerSideStream").Select(call => call.Headers["authorization"]), Is.EqualTo(new[] { $"Bearer {TInvestRig.Token}", $"Bearer {Other}" }));
        Assert.That(States(), Is.EqualTo(new[] { ExchangeStreamState.Lost, ExchangeStreamState.Restored }));
    }

    [Test]
    public async Task An_account_that_closed_its_last_trade_gives_way_at_the_next_opening_to_another_and_none_left_closes_the_stream()
    {
        int asked = 0;
        await using IExchangeSubscription stream = await Open(_ => Task.FromResult(Interlocked.Increment(ref asked) switch
        {
            1 => TInvestRig.Credentials,
            2 => ExchangeCredentials.TInvest(Other, OtherAccount),
            _ => null
        }));

        _rig.Broker.BreakStreams(StatusCode.Unavailable);
        await TInvestRig.Until("lost", () => States().Count == 1);
        await _rig.AdvanceUntil(() => States().Count == 2, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5));
        _rig.Broker.BreakStreams(StatusCode.Unavailable);
        await TInvestRig.Until("lost again", () => States().Count == 3);
        await _rig.AdvanceUntil(() => States().Count == 4, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5));

        Assert.That(States(), Is.EqualTo(new[] { ExchangeStreamState.Lost, ExchangeStreamState.Restored, ExchangeStreamState.Lost, ExchangeStreamState.Closed }));
        Assert.That(_rig.Broker.CallsOf("MarketDataServerSideStream").Select(call => call.Headers["authorization"]), Is.EqualTo(new[] { $"Bearer {TInvestRig.Token}", $"Bearer {Other}" }));
    }

    [Test]
    public async Task Opening_the_stream_counts_as_a_request_of_the_group_of_the_market_data()
    {
        await _rig.DisposeAsync();
        _rig = await TInvestRig.Start(_time, new TInvestLimits { MarketData = 1 });
        await using IExchangeSubscription stream = await Open();

        Assert.ThrowsAsync<ProfitFox.Application.Exceptions.ExchangePausedException>(() => _rig.Shares.LastPriceAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None));
        Assert.That(_rig.Broker.CallsOf("GetLastPrices"), Is.Empty);
    }

    [Test]
    public async Task A_stream_of_no_share_opens_nothing_and_disposes_cleanly()
    {
        IExchangeSubscription stream = await _rig.PriceStream.OpenAsync(_ => Task.FromResult<ExchangeCredentials?>(TInvestRig.Credentials), [], ticker => _tickers.Add(ticker), state => _states.Add(state), CancellationToken.None);

        await stream.DisposeAsync();

        Assert.That(_rig.Broker.Calls, Is.Empty);
    }

    [Test]
    public async Task A_share_the_broker_does_not_know_is_told_in_the_journal_and_the_known_ones_go_on()
    {
        await using IExchangeSubscription stream = await Open(null, TInvestRig.Uid, "uid-nowhere");

        _rig.Broker.SetPrice(TInvestRig.Uid, 305m);

        await TInvestRig.Until("the price", () => Tickers().Count == 1);
        Assert.That(States(), Is.Empty, "one share of two is taken");
        Assert.That(_rig.Log.Entries.Select(entry => entry.Message), Has.Some.Contain("not every share"));
    }
}
