using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Tests.Shared.Fakes.Exchange;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;
using ProfitFox.Tests.Unit.Application.Commands.Accounts;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Unit.Application.Services.Trades;

/// <summary>
///     Change edit-share-trade-stop-and-end, task 2.1 (design.md, decision 1): the price and the step of the price of the pair
///     of a trade — of Bybit for a trade on Bybit, of the broker of the account of the trade and the terms of the share for a
///     trade on a share — and «not known» when there is none.
/// </summary>
public sealed class TradeQuotesTests
{
    private const string Uid = "e6123145-9665-43e0-8413-cd61b8aa9b13";

    private Market _market = null!;
    private MemoryBroker _broker = null!;
    private MemoryExchangeAccountRepository _accounts = null!;
    private FakeSecretProtector _protector = null!;
    private Catalog _catalog = null!;
    private ExchangeAccount _account = null!;

    [SetUp]
    public async Task Account()
    {
        _market = new Market();
        _broker = new MemoryBroker();
        _accounts = new MemoryExchangeAccountRepository();
        _protector = new FakeSecretProtector();
        _catalog = new Catalog();
        _account = new ExchangeAccount(Guid.NewGuid(), "Акции", null, null, DateTimeOffset.UtcNow, Exchange: MarketExchange.TInvest, BrokerAccount: "2000123456");
        await _accounts.AddAsync(_account, _protector.Protect(_account.Id, "t.token"), CancellationToken.None);
    }

    [Test]
    public async Task A_trade_on_Bybit_reads_the_price_and_the_step_of_Bybit()
    {
        _market.Prices["SOLUSDT"] = 238.45m;
        _market.Rules["SOLUSDT"] = new PairRules("SOLUSDT", 0.1m, 0.1m, 5m, 0.01m, 50m, true);
        Trade trade = TradeGenerator.Long();

        decimal? price = await Quotes().PriceAsync(trade, CancellationToken.None);
        decimal? tick = await Quotes().TickAsync(trade, CancellationToken.None);

        Assert.That((price, tick), Is.EqualTo(((decimal?)238.45m, (decimal?)0.01m)));
        Assert.That(_broker.Calls, Is.Empty, "the broker of the shares is not asked");
    }

    [Test]
    public async Task A_trade_on_Bybit_without_its_price_or_its_rules_has_no_price_and_no_step()
    {
        Trade trade = TradeGenerator.Long();

        decimal? price = await Quotes().PriceAsync(trade, CancellationToken.None);
        decimal? tick = await Quotes().TickAsync(trade, CancellationToken.None);
        _market.Unavailable = true;
        decimal? silent = await Quotes().PriceAsync(trade, CancellationToken.None);
        decimal? silentTick = await Quotes().TickAsync(trade, CancellationToken.None);

        // Without the rules of Bybit the stop is taken without the step, as before (change hand-stop-over-loss-limit).
        Assert.That((price, tick, silent, silentTick), Is.EqualTo(((decimal?)null, (decimal?)0m, (decimal?)null, (decimal?)0m)));
    }

    [Test]
    public async Task A_trade_on_a_share_reads_the_last_price_at_the_broker_and_the_step_of_the_share()
    {
        _broker.Prices[Uid] = 68.60m;
        Trade trade = TradeGenerator.Share(_account.Id, symbol: "MSTT", uid: Uid);

        decimal? price = await Quotes().PriceAsync(trade, CancellationToken.None);
        decimal? tick = await Quotes().TickAsync(trade, CancellationToken.None);

        Assert.That((price, tick), Is.EqualTo(((decimal?)68.60m, (decimal?)0.05m)));
        Assert.That(_market.Asked, Is.Empty, "Bybit is not asked");
    }

    [Test]
    public async Task A_trade_on_a_share_without_a_price_at_the_broker_has_no_price()
    {
        Trade trade = TradeGenerator.Share(_account.Id, symbol: "MSTT", uid: Uid);

        decimal? none = await Quotes().PriceAsync(trade, CancellationToken.None);
        _broker.Prices[Uid] = 68.60m;
        _broker.Fault = name => name == nameof(MemoryBroker.LastPriceAsync) ? new ExchangePausedException(DateTimeOffset.UtcNow.AddSeconds(5), "market") : null;
        decimal? paused = await Quotes().PriceAsync(trade, CancellationToken.None);
        _broker.Fault = name => name == nameof(MemoryBroker.LastPriceAsync) ? new ExchangeUnavailableException("Т-Инвест не отвечает") : null;
        decimal? silent = await Quotes().PriceAsync(trade, CancellationToken.None);

        Assert.That((none, paused, silent), Is.EqualTo(((decimal?)null, (decimal?)null, (decimal?)null)));
    }

    [Test]
    public async Task A_trade_on_a_share_of_a_removed_account_or_an_unreadable_token_has_no_price()
    {
        _broker.Prices[Uid] = 68.60m;
        Trade removed = TradeGenerator.Share(Guid.NewGuid(), symbol: "MSTT", uid: Uid);
        Trade unreadable = TradeGenerator.Share(_account.Id, symbol: "MSTT", uid: Uid);

        decimal? gone = await Quotes().PriceAsync(removed, CancellationToken.None);
        _protector.Changed = true;
        decimal? locked = await Quotes().PriceAsync(unreadable, CancellationToken.None);

        Assert.That((gone, locked), Is.EqualTo(((decimal?)null, (decimal?)null)));
        Assert.That(_broker.Calls, Is.Empty);
    }

    [Test]
    public async Task A_share_not_in_the_catalog_or_a_catalog_that_does_not_answer_has_no_step()
    {
        Trade trade = TradeGenerator.Share(_account.Id, symbol: "GONE", uid: "uid-gone");

        decimal? missing = await Quotes().TickAsync(trade, CancellationToken.None);
        _catalog.Silent = true;
        decimal? silent = await Quotes().TickAsync(TradeGenerator.Share(_account.Id, symbol: "MSTT", uid: Uid), CancellationToken.None);

        // A share is never taken without its step: the broker refuses a price off it (design.md, sessions' decisions).
        Assert.That((missing, silent), Is.EqualTo(((decimal?)null, (decimal?)null)));
    }

    private TradeQuotes Quotes()
    {
        return new TradeQuotes(_market, _broker, _accounts, _protector, _catalog);
    }

    private sealed class Market : IExchangeMarket
    {
        public Dictionary<string, decimal> Prices { get; } = [];

        public Dictionary<string, PairRules> Rules { get; } = [];

        public List<string> Asked { get; } = [];

        public bool Unavailable { get; set; }

        public Task<decimal?> PriceAsync(string symbol, CancellationToken cancellationToken)
        {
            Asked.Add(symbol);
            return Unavailable ? throw new ExchangeUnavailableException("Bybit is unavailable") : Task.FromResult(Prices.TryGetValue(symbol, out decimal price) ? price : (decimal?)null);
        }

        public Task<PairRules?> RulesAsync(string symbol, CancellationToken cancellationToken)
        {
            Asked.Add(symbol);
            return Unavailable ? throw new ExchangeUnavailableException("Bybit is unavailable") : Task.FromResult(Rules.GetValueOrDefault(symbol));
        }

        public Task<IReadOnlyDictionary<string, decimal>> MarksAsync(IReadOnlyCollection<string> symbols, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class Catalog : IInstrumentCatalog
    {
        public bool Silent { get; set; }

        public Task<IReadOnlyList<Instrument>> LinearUsdtPerpetuals(CancellationToken cancellation)
        {
            return Silent ? throw new HistoryUnavailableException("the catalog did not answer") : Task.FromResult<IReadOnlyList<Instrument>>([new Instrument("sol", "SOLUSDT")]);
        }

        public Task<IReadOnlyList<Instrument>> Shares(IReadOnlyCollection<string> pairs, CancellationToken cancellation)
        {
            return Silent
                ? throw new HistoryUnavailableException("the catalog did not answer")
                : Task.FromResult<IReadOnlyList<Instrument>>([Instrument.ShareOf("mstt", "MSTT", new ShareTerms(Uid, "Мостотрест", 10, 0.05m, ShortEnabled: false))]);
        }
    }
}
