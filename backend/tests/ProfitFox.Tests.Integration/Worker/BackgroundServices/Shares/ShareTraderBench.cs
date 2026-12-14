using System.Reflection;
using System.Runtime.ExceptionServices;

using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Ports.Security;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Calendars;
using ProfitFox.Tests.Shared.Fakes.Exchange;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;
using ProfitFox.Tests.Shared.Logging;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Shares;

/// <summary>
///     The loop of the shares on the base of the tests with the broker in memory, its own time and a calendar of weekdays
///     with the main session 10:00–18:55 and the closing auction until 19:00 (change take-moex-idea-trades, design.md,
///     decision 13): a test makes the passes itself.
/// </summary>
internal sealed class ShareTraderBench
{
    public const string Uid = "e6123145-9665-43e0-8413-cd61b8aa9b13";
    public const string BrokerAccount = "2000123456";
    public const string Worker = "trader-shares";

    private readonly StaleHolding _stale;

    private ShareTraderBench(FakeTimeProvider time, MemoryBroker broker, ExchangeAccount account, ShareTrader trader, ListLogger log, StaleHolding stale)
    {
        _stale = stale;
        Time = time;
        Broker = broker;
        Account = account;
        Trader = trader;
        Log = log;
    }

    public FakeTimeProvider Time { get; }

    public MemoryBroker Broker { get; }

    public ExchangeAccount Account { get; }

    public ShareTrader Trader { get; }

    public ListLogger Log { get; }

    public static ITradeRepository Trades => BenchServices.Get<ITradeRepository>();

    /// <summary>
    ///     The trades the loop reads as held instead of the base while set: the books of a read made before a change of the
    ///     base, as a pass sees them when the owner changes a trade between its read and its write. The changes under the lock
    ///     of a trade go to the base all the same.
    /// </summary>
    public IReadOnlyList<TradeBook>? Stale
    {
        get => _stale.Books;
        set => _stale.Books = value;
    }

    public static TradeSettings Limits { get; } = new TradeSettings
    {
        MaxAmount = 20000m,
        MaxOpenTrades = 5,
        MaxTotalAmount = 100000m,
        MaxLossPercent = 3m,
        MaxDayLoss = 5000m,
        FeePercent = 0.05m,
        ExpiryMargin = TimeSpan.FromMinutes(1),
        EntryWait = TimeSpan.FromSeconds(30)
    };

    /// <summary>
    ///     A Tuesday, 2 December 2026, at <paramref name="hour" />:<paramref name="minute" /> of Moscow by default.
    /// </summary>
    public static async Task<ShareTraderBench> Start(int hour = 12, int minute = 0, bool enabled = true, bool shorts = true, TradeSettings? limits = null, DateOnly? day = null, TradingCalendar? calendar = null)
    {
        await BenchDatabase.Reset();
        DateOnly today = day ?? new DateOnly(2026, 12, 1);
        var time = new FakeTimeProvider(MoexDays.Msk(today, hour, minute));
        var broker = new MemoryBroker(time);
        broker.Prices[Uid] = 306.70m;
        broker.Lots[Uid] = 10m;
        var account = new ExchangeAccount(Guid.NewGuid(), "Акции", null, null, time.GetUtcNow(), Exchange: MarketExchange.TInvest, BrokerAccount: BrokerAccount, BrokerAccountName: "Брокерский счёт");
        ISecretProtector protector = BenchServices.Get<ISecretProtector>();
        await BenchServices.Get<IExchangeAccountRepository>().AddAsync(account, protector.Protect(account.Id, "t.test-token"), CancellationToken.None);
        await BenchServices.Get<ITradeSettingsRepository>().SaveAsync(MarketExchange.TInvest, limits ?? Limits, CancellationToken.None);
        Assert.That(await BenchServices.Get<ITraderLeaseRepository>().TakeAsync(Worker, TimeSpan.FromHours(1), CancellationToken.None), Is.True);
        var log = new ListLogger();
        var stale = StaleHolding.Over(Trades);
        var trader = new ShareTrader(
            (ITradeRepository)stale,
            BenchServices.Get<ITradeHaltRepository>(),
            BenchServices.Get<ITradeSettingsRepository>(),
            BenchServices.Get<IExchangeAccountRepository>(),
            broker,
            broker,
            broker,
            new Calendars(calendar ?? MoexDays.Calendar(today.AddDays(-14), today.AddDays(30))),
            protector,
            new TradingSettings(),
            new TInvestTrading { Enabled = enabled, Shorts = shorts },
            time,
            new ListLogger<ShareTrader>(log)) { Worker = Worker };
        return new ShareTraderBench(time, broker, account, trader, log, stale);
    }

    /// <summary>
    ///     A trade on <see cref="Uid" /> waiting for its entry, written as the entry writes it: 3 lots by default.
    /// </summary>
    public async Task<Trade> Pending(TradeSide side = TradeSide.Long, decimal lots = 3m, decimal? stop = null, decimal? target = 318.00m, TimeSpan? after = null, TimeSpan? ideaAgo = null, int stopAttempts = 3, string symbol = "SBER", string uid = Uid, decimal price = 306.70m)
    {
        DateTimeOffset now = Time.GetUtcNow();
        Broker.Prices[uid] = price;
        Broker.Lots.TryAdd(uid, 10m);
        Trade trade = TradeGenerator.Share(Account.Id, symbol: symbol, side: side, lots: lots, price: price, created: now, stop: stop ?? (side == TradeSide.Long ? price - 8.70m : price + 9.30m), target: target is null ? null : side == TradeSide.Long ? target + (price - 306.70m) : price - 10.70m, after: after, stopAttempts: stopAttempts, uid: uid);
        trade = Copy(trade, now - (ideaAgo ?? TimeSpan.FromMinutes(10)));
        var entry = new TradeOrder(trade.Id, 1, TradeOrderPurpose.Entry, null, trade.Quantity, TradeOrderStatus.Pending, 0, now, null, null, now, RequestId: Guid.NewGuid());
        Assert.That(await Trades.OpenAsync(trade, entry, 10, 1000000m, CancellationToken.None), Is.Null);
        return trade;
    }

    /// <summary>
    ///     A trade entered and with its stop orders placed, after two passes.
    /// </summary>
    public async Task<Trade> Open(TradeSide side = TradeSide.Long, decimal? target = 318.00m, TimeSpan? after = null, TimeSpan? ideaAgo = null, int stopAttempts = 3, decimal lots = 3m, string symbol = "SBER", string uid = Uid, decimal price = 306.70m)
    {
        Trade trade = await Pending(side, lots, target: target, after: after, ideaAgo: ideaAgo, stopAttempts: stopAttempts, symbol: symbol, uid: uid, price: price);
        await Pass();
        await Pass();
        Assert.That((await Read(trade.Id)).State, Is.EqualTo(TradeState.Open));
        return trade;
    }

    /// <summary>
    ///     One pass of the loop with the messages of the streams before and after it.
    /// </summary>
    public async Task Pass(int times = 1)
    {
        for (int index = 0; index < times; index++)
        {
            await Trader.TakeAllAsync(CancellationToken.None);
            await Trader.PassAsync(CancellationToken.None);
            await Trader.TakeAllAsync(CancellationToken.None);
        }
    }

    /// <summary>
    ///     Moves the time and makes a pass.
    /// </summary>
    public async Task After(TimeSpan wait, int passes = 1)
    {
        Time.Advance(wait);
        await Pass(passes);
    }

    public static async Task<Trade> Read(Guid id)
    {
        return (await Trades.FindAsync(id, CancellationToken.None))!;
    }

    public static async Task<TradeBook> Book(Guid id)
    {
        return (await Trades.ChangeAsync(id, null, _ => false, null, CancellationToken.None))!;
    }

    // The trade with the moment of its idea.
    private static Trade Copy(Trade trade, DateTimeOffset ideaMoment)
    {
        return new Trade
        {
            Id = trade.Id,
            IdeaId = trade.IdeaId,
            Symbol = trade.Symbol,
            Exchange = trade.Exchange,
            InstrumentUid = trade.InstrumentUid,
            Lot = trade.Lot,
            Currency = trade.Currency,
            FeeRate = trade.FeeRate,
            IdeaAfter = trade.IdeaAfter,
            Side = trade.Side,
            StrategyId = trade.StrategyId,
            Strategy = trade.Strategy,
            Version = trade.Version,
            Timeframe = trade.Timeframe,
            IdeaMoment = ideaMoment,
            IdeaUntil = trade.IdeaUntil,
            Until = trade.Until,
            IdeaEntry = trade.IdeaEntry,
            AccountId = trade.AccountId,
            AccountName = trade.AccountName,
            Amount = trade.Amount,
            Leverage = trade.Leverage,
            ClickPrice = trade.ClickPrice,
            Quantity = trade.Quantity,
            Stop = trade.Stop,
            StopSource = trade.StopSource,
            Target = trade.Target,
            EntryWait = trade.EntryWait,
            StopAttempts = trade.StopAttempts,
            CreatedAt = trade.CreatedAt
        };
    }

    /// <summary>
    ///     The repository of the trades as it is, but for the trades held while <see cref="Books" /> is set.
    /// </summary>
    public class StaleHolding : DispatchProxy
    {
        private ITradeRepository _inner = null!;

        public IReadOnlyList<TradeBook>? Books { get; set; }

        public static StaleHolding Over(ITradeRepository inner)
        {
            var proxy = (StaleHolding)(object)Create<ITradeRepository, StaleHolding>();
            proxy._inner = inner;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name == nameof(ITradeRepository.HoldingAsync) && Books is { } books)
            {
                return Task.FromResult(books);
            }

            try
            {
                return targetMethod.Invoke(_inner, args);
            }
            catch (TargetInvocationException exception) when (exception.InnerException is { } inner)
            {
                ExceptionDispatchInfo.Capture(inner).Throw();
                throw;
            }
        }
    }

    private sealed class Calendars(TradingCalendar calendar) : ITradingCalendarProvider
    {
        public ValueTask<TradingCalendar> Get(MarketExchange exchange, CancellationToken cancellation)
        {
            return ValueTask.FromResult(exchange == MarketExchange.TInvest ? calendar : TradingCalendar.Always);
        }
    }
}
