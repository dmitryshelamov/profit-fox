using Dapper;

using MediatR;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

using Npgsql;

using ProfitFox.Application.Ports.Exchange;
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
using ProfitFox.Infrastructure;
using ProfitFox.Tests.Shared.Calendars;
using ProfitFox.Tests.Shared.Fakes.Exchange;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Application.Commands.Trades;

/// <summary>
///     The commands of the window of a trade on a share over the base of the tests (change edit-share-trade-stop-and-end): the
///     broker in memory, the catalog with <c>MSTT</c> — step of the price <c>0.05</c> —, a calendar of weekdays with the main
///     session 10:00–18:55 and the auction until 19:00, and its own time; Tuesday, 1 December 2026, 12:00 of Moscow by default.
/// </summary>
internal sealed class ShareCommandBench : IAsyncDisposable
{
    public const string Uid = "mstt-uid";
    public const string Token = "t.test-token";

    private ShareCommandBench(ServiceProvider services, FakeTimeProvider time, MemoryBroker broker, ExchangeAccount account)
    {
        Services = services;
        Time = time;
        Broker = broker;
        Account = account;
    }

    public ServiceProvider Services { get; }

    public FakeTimeProvider Time { get; }

    public MemoryBroker Broker { get; }

    public ExchangeAccount Account { get; }

    public ISender Sender => Services.GetRequiredService<ISender>();

    public ITradeRepository Trades => Services.GetRequiredService<ITradeRepository>();

    public static async Task<ShareCommandBench> Start(DateTimeOffset? now = null, TradeSettings? limits = null)
    {
        await BenchDatabase.Reset();
        var time = new FakeTimeProvider(now ?? MoexDays.Msk(2026, 12, 1, 12));
        var broker = new MemoryBroker(time);
        broker.Prices[Uid] = 68.60m;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(BenchDatabase.Settings(BenchDatabase.ConnectionString));
        Register(services, time, broker);
        ServiceProvider provider = services.BuildServiceProvider();
        var account = new ExchangeAccount(Guid.NewGuid(), "Акции", null, null, time.GetUtcNow(), Exchange: MarketExchange.TInvest, BrokerAccount: "2000123456");
        await provider.GetRequiredService<IExchangeAccountRepository>().AddAsync(account, provider.GetRequiredService<ISecretProtector>().Protect(account.Id, Token), CancellationToken.None);
        await provider.GetRequiredService<ITradeSettingsRepository>().SaveAsync(MarketExchange.TInvest, limits ?? new TradeSettings { MaxLossPercent = 3m }, CancellationToken.None);
        return new ShareCommandBench(provider, time, broker, account);
    }

    /// <summary>
    ///     A long of <c>MSTT</c>, 10 shares in lots of one, entered at <c>68.40</c> with the stop <c>67.70</c> of the idea, open
    ///     after its fill; with <paramref name="state" /> it is moved to that state afterwards.
    /// </summary>
    public async Task<Trade> Open(string? state = null, decimal? ideaStop = 67.70m, TimeSpan? after = null)
    {
        DateTimeOffset now = Time.GetUtcNow();
        Trade trade = TradeGenerator.Share(Account.Id, symbol: "MSTT", lots: 10m, lot: 1m, price: 68.40m, stop: 67.70m, target: null, created: now, after: after, uid: Uid);
        Assert.That(await Trades.OpenAsync(trade, TradeGenerator.Order(trade, 1, TradeOrderPurpose.Entry), 100, 1_000_000m, CancellationToken.None), Is.Null);
        await Trades.ChangeAsync(trade.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("ti:o1:t1", trade.Id, TradeSide.Long, 68.40m, 10m, 0.34m, FillKind.Entry, null, now));
            book.Trade.Apply(book.Fills);
            return true;
        }, null, CancellationToken.None);
        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        await connection.ExecuteAsync("UPDATE trades SET idea_stop = @IdeaStop WHERE id = @Id", new { IdeaStop = ideaStop, trade.Id });
        if (state is not null)
        {
            await connection.ExecuteAsync("UPDATE trades SET state = @State WHERE id = @Id", new { State = state, trade.Id });
        }

        return await Read(trade.Id);
    }

    /// <summary>
    ///     Registers the broker, the catalog, the calendar and the time of this bench, e.g. in the services of the test API.
    /// </summary>
    public void Use(IServiceCollection services)
    {
        Register(services, Time, Broker);
    }

    private static void Register(IServiceCollection services, TimeProvider time, MemoryBroker broker)
    {
        services.AddSingleton(time);
        services.AddSingleton<IShareBroker>(broker);
        services.AddSingleton<IShareBrokerStream>(broker);
        services.AddSingleton<ISharePriceStream>(broker);
        services.AddSingleton<IInstrumentCatalog>(new Catalog());
        services.AddSingleton<ITradingCalendarProvider>(new Calendars(MoexDays.Calendar(new DateOnly(2026, 11, 16), new DateOnly(2026, 12, 31))));
        services.AddSingleton(new TInvestTrading { Enabled = true, Shorts = true });
    }

    public async Task<Trade> Read(Guid id)
    {
        return (await Trades.FindAsync(id, CancellationToken.None))!;
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
    }

    private sealed class Catalog : IInstrumentCatalog
    {
        public Task<IReadOnlyList<Instrument>> LinearUsdtPerpetuals(CancellationToken cancellation)
        {
            return Task.FromResult<IReadOnlyList<Instrument>>([]);
        }

        public Task<IReadOnlyList<Instrument>> Shares(IReadOnlyCollection<string> pairs, CancellationToken cancellation)
        {
            return Task.FromResult<IReadOnlyList<Instrument>>([Instrument.ShareOf("mstt", "MSTT", new ShareTerms(Uid, "Мостотрест", 1m, 0.05m, false))]);
        }
    }

    private sealed class Calendars(TradingCalendar calendar) : ITradingCalendarProvider
    {
        public ValueTask<TradingCalendar> Get(MarketExchange exchange, CancellationToken cancellation)
        {
            return ValueTask.FromResult(calendar);
        }
    }
}
