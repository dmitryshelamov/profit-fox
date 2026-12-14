using Dapper;

using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Ports.Security;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Tests.Integration.Worker.BackgroundServices.Trades;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Shares;

/// <summary>
///     Change take-moex-idea-trades, task 4.3 (design.md, decision 15; spec idea-trades «Брокер не отвечает»): under one lease
///     each exchange has its own loop — a call of the broker that never answers does not hold the end of a trade of Bybit, and
///     the loss of the lease stops both loops.
/// </summary>
[NonParallelizable]
public sealed class ExchangesApartTests
{
    private TraderBench _bench = null!;

    [SetUp]
    public async Task Start()
    {
        _bench = await TraderBench.Start();
    }

    [TearDown]
    public async Task Stop()
    {
        await _bench.DisposeAsync();
    }

    [Test]
    public async Task A_broker_that_does_not_answer_does_not_hold_the_end_of_a_trade_of_Bybit_and_the_lost_lease_stops_both()
    {
        var broker = new SilentBroker();
        await ShareWaiting();
        WorkerHost worker = await _bench.Worker(overrides: services =>
        {
            services.AddSingleton<IShareBroker>(broker);
            services.AddSingleton<IShareBrokerStream>(broker);
            services.AddSingleton<ISharePriceStream>(broker);
            services.AddSingleton<ITradingCalendarProvider>(new AlwaysOpen());
        });
        Trade trade = await _bench.Enter(await _bench.Idea(left: TimeSpan.FromSeconds(5)));
        await _bench.Until(trade.Id, TradeState.Open);
        await Poll.Until("the loop of the shares waits for the broker", () => Task.FromResult(broker.Waiting > 0));

        Trade closed = await _bench.Until(trade.Id, TradeState.Closed, TimeSpan.FromSeconds(15));
        DateTimeOffset end = trade.Until!.Value;
        await worker.Services.GetRequiredService<ITraderLeaseRepository>().ReleaseAsync("trader-1", CancellationToken.None);
        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync("UPDATE trader_lease SET worker = 'another', until = now() + interval '1 minute'");
        }

        await Poll.Until("the call of the broker is cancelled with the lease", () => Task.FromResult(broker.Cancelled > 0));

        Assert.That(closed.CloseReason, Is.EqualTo(TradeCloseReason.Time));
        Assert.That(closed.ClosedAt!.Value - end, Is.LessThan(TimeSpan.FromSeconds(3)), "closed within two ticks of its end");
    }

    // A trade on a share waiting for its entry: the loop of the shares calls the broker for it.
    private async Task ShareWaiting()
    {
        var account = new ExchangeAccount(Guid.NewGuid(), "Акции", null, null, DateTimeOffset.UtcNow, Exchange: MarketExchange.TInvest, BrokerAccount: "2000123456");
        await _bench.Api.Services.GetRequiredService<IExchangeAccountRepository>().AddAsync(account, _bench.Api.Services.GetRequiredService<ISecretProtector>().Protect(account.Id, "t.test-token"), CancellationToken.None);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Trade share = TradeGenerator.Share(account.Id, created: now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)), entryWait: TimeSpan.FromMinutes(10));
        var entry = new TradeOrder(share.Id, 1, TradeOrderPurpose.Entry, null, share.Quantity, TradeOrderStatus.Pending, 0, share.CreatedAt, null, null, share.CreatedAt, RequestId: Guid.NewGuid());
        Assert.That(await _bench.Trades.OpenAsync(share, entry, 10, 1000000m, CancellationToken.None), Is.Null);
        await _bench.Api.Services.GetRequiredService<ITradeSettingsRepository>().SaveAsync(MarketExchange.TInvest, new TradeSettings { MaxAmount = 20000m, MaxOpenTrades = 5, MaxTotalAmount = 100000m, MaxLossPercent = 3m, MaxDayLoss = 5000m, FeePercent = 0.05m }, CancellationToken.None);
    }

    // A broker every call of which waits until it is cancelled.
    private sealed class SilentBroker : IShareBroker, IShareBrokerStream, ISharePriceStream
    {
        private int _waiting;
        private int _cancelled;

        public int Waiting => Volatile.Read(ref _waiting);

        public int Cancelled => Volatile.Read(ref _cancelled);

        public Task<decimal?> LastPriceAsync(ExchangeCredentials credentials, string uid, CancellationToken cancellationToken)
        {
            return Never<decimal?>(cancellationToken);
        }

        public Task<ShareTradingStatus> TradingStatusAsync(ExchangeCredentials credentials, string uid, CancellationToken cancellationToken)
        {
            return Never<ShareTradingStatus>(cancellationToken);
        }

        public Task<IReadOnlyList<ExchangePosition>> PositionsAsync(ExchangeCredentials credentials, CancellationToken cancellationToken)
        {
            return Never<IReadOnlyList<ExchangePosition>>(cancellationToken);
        }

        public Task<long> MaxShortLotsAsync(ExchangeCredentials credentials, string uid, decimal price, CancellationToken cancellationToken)
        {
            return Never<long>(cancellationToken);
        }

        public Task<ExchangeAnswer> PostOrderAsync(ExchangeCredentials credentials, BrokerOrder order, CancellationToken cancellationToken)
        {
            return Never<ExchangeAnswer>(cancellationToken);
        }

        public Task<BrokerOrderState?> OrderStateAsync(ExchangeCredentials credentials, Guid requestId, decimal lot, CancellationToken cancellationToken)
        {
            return Never<BrokerOrderState?>(cancellationToken);
        }

        public Task<IReadOnlyList<BrokerStopOrder>> StopOrdersAsync(ExchangeCredentials credentials, bool executed, CancellationToken cancellationToken)
        {
            return Never<IReadOnlyList<BrokerStopOrder>>(cancellationToken);
        }

        public Task<ExchangeAnswer> PostStopOrderAsync(ExchangeCredentials credentials, BrokerStopOrderRequest order, CancellationToken cancellationToken)
        {
            return Never<ExchangeAnswer>(cancellationToken);
        }

        public Task<ExchangeAnswer> CancelStopOrderAsync(ExchangeCredentials credentials, string stopOrderId, CancellationToken cancellationToken)
        {
            return Never<ExchangeAnswer>(cancellationToken);
        }

        public Task<IReadOnlyList<BrokerOperation>> OperationsAsync(ExchangeCredentials credentials, string? uid, DateTimeOffset from, CancellationToken cancellationToken)
        {
            return Never<IReadOnlyList<BrokerOperation>>(cancellationToken);
        }

        public Task<decimal?> FeeRateAsync(ExchangeCredentials credentials, string uid, decimal price, decimal lot, CancellationToken cancellationToken)
        {
            return Never<decimal?>(cancellationToken);
        }

        public Task<IExchangeSubscription> OpenAsync(Func<CancellationToken, Task<ExchangeCredentials?>> credentials, Action<ExchangeMessage> onMessage, Action<ExchangeStreamState> onState, CancellationToken cancellationToken)
        {
            return Never<IExchangeSubscription>(cancellationToken);
        }

        public Task<IExchangeSubscription> OpenAsync(Func<CancellationToken, Task<ExchangeCredentials?>> credentials, IReadOnlyCollection<string> uids, Action<ExchangeTicker> onTicker, Action<ExchangeStreamState> onState, CancellationToken cancellationToken)
        {
            return Never<IExchangeSubscription>(cancellationToken);
        }

        private async Task<T> Never<T>(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _waiting);
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                throw new InvalidOperationException("unreachable");
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref _cancelled);
                throw;
            }
        }
    }

    private sealed class AlwaysOpen : ITradingCalendarProvider
    {
        public ValueTask<TradingCalendar> Get(MarketExchange exchange, CancellationToken cancellation)
        {
            return ValueTask.FromResult(TradingCalendar.Always);
        }
    }
}
