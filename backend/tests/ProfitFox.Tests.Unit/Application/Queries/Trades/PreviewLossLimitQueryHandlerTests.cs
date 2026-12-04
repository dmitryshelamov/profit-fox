using ProfitFox.Application.Contracts.Trades;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Queries.Trades;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Lists;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

namespace ProfitFox.Tests.Unit.Application.Queries.Trades;

/// <summary>
///     Change apply-loss-limit-to-open-trades, task 6.1 (design.md, decision 6; spec trade-risk «Предупреждение о смене
///     предела»): what a new limit of the loss would do to the trades waiting for their entry and open, counted as the trading
///     Worker counts it, by the rules and the prices of the exchange now, with nothing changed.
/// </summary>
public sealed class PreviewLossLimitQueryHandlerTests
{
    private Market _market = null!;
    private List<TradeBook> _holding = null!;

    [SetUp]
    public void Empty()
    {
        _market = new Market();
        _holding = [];
    }

    // Spec «Две сделки подтянутся, одна закроется».
    [Test]
    public async Task Two_trades_get_a_nearer_stop_and_a_short_past_the_new_stop_closes()
    {
        Trade xpin = Open("XPINUSDT", TradeSide.Long, 100m, 90m, 100m);
        Trade lab = Open("LABUSDT", TradeSide.Short, 100m, 110m, 96m);
        Trade nes = Open("NESUSDT", TradeSide.Short, 0.3133m, 0.3446m, 0.3290m, tick: 0.0001m);

        IReadOnlyList<LossLimitPreviewRow> rows = await Preview(3m);

        Assert.That(rows, Is.EqualTo(new[]
        {
            new LossLimitPreviewRow(xpin.Id, "XPINUSDT", TradeSide.Long, 90m, 97m, StopSource.Limit, false, 0m, true),
            new LossLimitPreviewRow(lab.Id, "LABUSDT", TradeSide.Short, 110m, 103m, StopSource.Limit, false, 4m, true),
            new LossLimitPreviewRow(nes.Id, "NESUSDT", TradeSide.Short, 0.3446m, 0.3226m, StopSource.Limit, true, -5.01m, true)
        }));
        Assert.That((xpin.Stop, xpin.LossLimit, xpin.StopMoved), Is.EqualTo((90m, (decimal?)10m, false)), "nothing changes");
    }

    // Spec «Цена пары, которую биржа не дала».
    [Test]
    public async Task A_pair_without_a_price_is_told_with_its_new_stop_and_does_not_close()
    {
        Trade trade = Open("NESUSDT", TradeSide.Short, 0.3133m, 0.3446m, null, tick: 0.0001m);
        _market.Unavailable.Add("NESUSDT");

        IReadOnlyList<LossLimitPreviewRow> rows = await Preview(3m);

        Assert.That(rows, Is.EqualTo(new[] { new LossLimitPreviewRow(trade.Id, "NESUSDT", TradeSide.Short, 0.3446m, 0.3226m, StopSource.Limit, false, null, false) }));
    }

    // Spec «Стоп идеи ближе обоих пределов» and the states that are not counted anew.
    [Test]
    public async Task A_trade_whose_stop_stays_and_one_that_closes_are_not_told()
    {
        Open("XPINUSDT", TradeSide.Long, 100m, 98m, 100m, ideaStop: 98m, source: StopSource.Idea);
        Trade closing = Open("LABUSDT", TradeSide.Short, 100m, 110m, 96m);
        closing.StartClosing();

        Assert.That(await Preview(3m), Is.Empty);
    }

    // Change hand-stop-over-loss-limit, task 3.4; spec «Сделка со стопом руками»: its stop stays, so it is neither among the
    // stops that change nor among the trades that close.
    [Test]
    public async Task A_trade_with_a_stop_set_by_hand_is_not_told()
    {
        Open("XPINUSDT", TradeSide.Long, 100m, 90m, 100m, source: StopSource.Hand);
        Trade lab = Open("LABUSDT", TradeSide.Short, 100m, 110m, 96m);
        Open("NESUSDT", TradeSide.Short, 0.3133m, 0.3446m, 0.3290m, tick: 0.0001m, source: StopSource.Hand);

        IReadOnlyList<LossLimitPreviewRow> rows = await Preview(3m);

        Assert.That(rows.Select(row => row.TradeId), Is.EqualTo(new[] { lab.Id }));
    }

    // A trade waiting for its entry gets its new stop with the entry: it never closes by the market.
    [Test]
    public async Task A_trade_waiting_for_its_entry_past_the_new_stop_does_not_close()
    {
        Trade trade = TradeGenerator.Long(symbol: "NESUSDT", side: TradeSide.Short, clickPrice: 0.3133m, stop: 0.3446m, stopSource: StopSource.Limit, lossLimit: 10m, target: null);
        Hold(trade, 0.3290m, 0.0001m);

        IReadOnlyList<LossLimitPreviewRow> rows = await Preview(3m);

        Assert.That((rows.Single().NewStop, rows.Single().Closes), Is.EqualTo((0.3226m, false)));
    }

    [Test]
    public void A_limit_out_of_the_rules_is_refused_at_its_field()
    {
        var handler = new PreviewLossLimitQueryHandler(new Trades(_holding), new Settings(), _market);

        TradeSettingsRequestException? refused = Assert.ThrowsAsync<TradeSettingsRequestException>(() => handler.Handle(new PreviewLossLimitQuery(17m), CancellationToken.None));

        Assert.That(refused!.Problems.Select(problem => (problem.Field, problem.Code)), Is.EqualTo(new[] { ("maxLossPercent", "TooWide") }));
        Assert.ThrowsAsync<TradeSettingsRequestException>(() => handler.Handle(new PreviewLossLimitQuery(0m), CancellationToken.None));
    }

    private Task<IReadOnlyList<LossLimitPreviewRow>> Preview(decimal percent)
    {
        return new PreviewLossLimitQueryHandler(new Trades(_holding), new Settings(), _market).Handle(new PreviewLossLimitQuery(percent), CancellationToken.None);
    }

    // An open trade of 100 USDT at 3× at the price of the click, with its stop by the limit of 10 % unless the test gives it.
    private Trade Open(string symbol, TradeSide side, decimal click, decimal stop, decimal? price, decimal tick = 0.01m, decimal? ideaStop = null, StopSource source = StopSource.Limit)
    {
        Trade trade = TradeGenerator.Long(symbol: symbol, side: side, clickPrice: click, stop: stop, stopSource: source, ideaStop: ideaStop, lossLimit: 10m, target: null);
        trade.Apply([new TradeFill($"e-{symbol}", trade.Id, side, click, trade.Quantity, 0m, FillKind.Entry, null, TradeGenerator.Click.AddSeconds(1))]);
        Hold(trade, price, tick);
        return trade;
    }

    private void Hold(Trade trade, decimal? price, decimal tick)
    {
        _holding.Add(new TradeBook(trade, [], [], new HashSet<string>()));
        _market.Rules[trade.Symbol] = new PairRules(trade.Symbol, 0.1m, 0.1m, 5m, tick, 50m, true);
        if (price is { } known)
        {
            _market.Prices[trade.Symbol] = known;
        }
    }

    private sealed class Settings : ITradeSettingsRepository
    {
        public Task<TradeSettings> GetAsync(Exchange exchange, CancellationToken cancellationToken)
        {
            return Task.FromResult(new TradeSettings { Leverage = 3, MaxLossPercent = 10m });
        }

        public Task SaveAsync(Exchange exchange, TradeSettings settings, CancellationToken cancellationToken)
        {
            throw new InvalidOperationException("The preview saves nothing.");
        }
    }

    private sealed class Market : IExchangeMarket
    {
        public Dictionary<string, decimal> Prices { get; } = [];

        public Dictionary<string, PairRules> Rules { get; } = [];

        public HashSet<string> Unavailable { get; } = [];

        public Task<decimal?> PriceAsync(string symbol, CancellationToken cancellationToken)
        {
            if (Unavailable.Contains(symbol))
            {
                throw new ExchangeUnavailableException("Bybit is unavailable: no answer");
            }

            return Task.FromResult(Prices.TryGetValue(symbol, out decimal price) ? price : (decimal?)null);
        }

        public Task<PairRules?> RulesAsync(string symbol, CancellationToken cancellationToken)
        {
            return Task.FromResult(Rules.GetValueOrDefault(symbol));
        }

        public Task<IReadOnlyDictionary<string, decimal>> MarksAsync(IReadOnlyCollection<string> symbols, CancellationToken cancellationToken)
        {
            throw new InvalidOperationException("The preview reads the price of each pair.");
        }
    }

    // The trades that hold their pairs; the preview reads nothing else and writes nothing.
    private sealed class Trades(IReadOnlyList<TradeBook> holding) : ITradeRepository
    {
        public Task<IReadOnlyList<TradeBook>> HoldingAsync(Exchange exchange, CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<TradeBook>>([.. holding.Where(book => book.Trade.Exchange == exchange)]);
        }

        public Task<IReadOnlyList<TradeBook>> EstimatedAsync(Exchange exchange, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlySet<string>> StopOrderIdsAsync(Guid accountId, string instrumentUid, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<bool> CarryOnceAsync(string operationId, Guid accountId, decimal amount, DateTimeOffset chargedAt, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<TradeBook>> HoldingAsync(CancellationToken cancellationToken)
        {
            return Task.FromResult(holding);
        }

        public Task<EntryRefusal?> OpenAsync(Trade trade, TradeOrder entry, int maxOpenTrades, decimal maxTotalAmount, CancellationToken cancellationToken)
        {
            throw Unused();
        }

        public Task<(TradeBook? Book, EntryRefusal? Refusal)> AddAsync(Guid id, decimal amount, decimal maxTotalAmount, Func<TradeBook, EntryRefusal?> add, CancellationToken cancellationToken)
        {
            throw Unused();
        }

        public Task<(int Open, decimal Amount, bool PairTaken)> CountersAsync(Exchange exchange, Guid? accountId, string symbol, CancellationToken cancellationToken)
        {
            throw Unused();
        }

        public Task<Trade?> FindAsync(Guid id, CancellationToken cancellationToken)
        {
            throw Unused();
        }

        public Task<IReadOnlyList<TradeBook>> UnsettledAsync(Exchange exchange, CancellationToken cancellationToken)
        {
            throw Unused();
        }

        public Task<IReadOnlyList<TradeFill>> FillsAsync(Guid tradeId, CancellationToken cancellationToken)
        {
            throw Unused();
        }

        public Task<TradeBook?> BookAsync(Guid id, CancellationToken cancellationToken)
        {
            throw Unused();
        }

        public Task<TradeBook?> ChangeAsync(Guid id, string? worker, Func<TradeBook, bool> change, IReadOnlyCollection<string>? probe, CancellationToken cancellationToken)
        {
            throw Unused();
        }

        public Task MarkAsync(string worker, IReadOnlyDictionary<Guid, decimal> unrealised, DateTimeOffset at, CancellationToken cancellationToken)
        {
            throw Unused();
        }

        public Task<IReadOnlyDictionary<Guid, (Guid TradeId, TradeState State)>> ByIdeasAsync(IReadOnlyCollection<Guid> ideaIds, CancellationToken cancellationToken)
        {
            throw Unused();
        }

        public Task<ListPage<TradeListItem>> ListAsync(TradeListQuery query, CancellationToken cancellationToken)
        {
            throw Unused();
        }

        public Task<TradeListItem?> ItemAsync(Guid id, CancellationToken cancellationToken)
        {
            throw Unused();
        }

        public Task<(int Open, int Closed, decimal Result, decimal Fees, decimal Unrealised)> CountsAsync(Exchange exchange, CancellationToken cancellationToken)
        {
            throw Unused();
        }

        public Task<(IReadOnlyList<(DateTimeOffset ClosedAt, decimal Result)> Closed, IReadOnlyList<decimal> Open)> DayAsync(Exchange exchange, DateTimeOffset from, CancellationToken cancellationToken)
        {
            throw Unused();
        }

        public Task<bool> HoldsAnyAsync(Guid accountId, CancellationToken cancellationToken)
        {
            throw Unused();
        }

        private static InvalidOperationException Unused()
        {
            return new InvalidOperationException("The preview only reads the trades that hold their pairs.");
        }
    }
}
