using MediatR;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Contracts.Trades;
using ProfitFox.Application.Commands.Trades.OpenTrade;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Ports.Security;
using ProfitFox.Application.Queries.Trades;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Accounts.Enums;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Infrastructure;
using ProfitFox.Tests.Shared.Calendars;
using ProfitFox.Tests.Shared.Fakes.Exchange;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Application.Commands.Trades;

/// <summary>
///     Change take-moex-idea-trades, tasks 7.1–7.4 (design.md, decisions 3, 4 and 17): the count and the checks of an entry
///     into an idea of a share, read at the broker in memory — the price, the trading of the share, the account, the free
///     roubles, the margin trading and the lots for a short — and the trade the entry writes.
/// </summary>
[NonParallelizable]
public sealed class ShareEntryCommandTests
{
    private const string Token = "t.test-token";
    private const string Uid = "e6123145-9665-43e0-8413-cd61b8aa9b13";
    private static readonly ShareTerms Sber = new ShareTerms(Uid, "Сбер Банк", 10m, 0.01m, true);
    private static readonly ShareTerms Gazp = new ShareTerms("gazp-uid", "Газпром", 10m, 0.01m, false);
    private ServiceProvider _services = null!;
    private FakeTimeProvider _time = null!;
    private MemoryBroker _broker = null!;
    private FakeTInvestReader _reader = null!;
    private ExchangeAccount _account = null!;

    [TearDown]
    public async Task Stop()
    {
        await _services.DisposeAsync();
    }

    // Spec idea-trades «Лонг по идее акции», «Сделка по акции в рублях», «Три лота»; task 7.4: the guard of add-moex-ideas is
    // gone.
    [Test]
    public async Task A_long_by_an_idea_of_a_share_writes_a_trade_in_roubles_and_lots()
    {
        await Start();
        Idea idea = await Idea();

        Trade trade = await Send(new OpenTradeCommand(idea.Id, null, 10000m));

        TradeBook book = (await _services.GetRequiredService<ITradeRepository>().HoldingAsync(MarketExchange.TInvest, CancellationToken.None)).Single();
        Assert.Multiple(() =>
        {
            Assert.That((trade.Exchange, trade.Currency, trade.InstrumentUid, trade.Lot), Is.EqualTo((MarketExchange.TInvest, "RUB", Uid, 10m)));
            Assert.That((trade.Quantity, trade.Amount, trade.Leverage, trade.AccountName), Is.EqualTo((30m, 9201.00m, 1, "Акции")));
            Assert.That((trade.FeeRate, trade.IdeaAfter, trade.Plan.Empty), Is.EqualTo(((decimal?)0.0005m, (TimeSpan?)TimeSpan.FromHours(4), true)));
            Assert.That(book.Orders.Single().RequestId, Is.Not.Null, "the key of the request is written with the entry");
        });
    }

    // Spec idea-trades «Расчёт лонга по акции».
    [Test]
    public async Task The_count_of_a_long_gives_lots_shares_the_value_and_the_distances()
    {
        await Start();
        Idea idea = await Idea(stop: 300.00, target: 318.00);

        EntryPreviewInternal preview = await Send(new PreviewEntryQuery(idea.Id, null, 10000m));

        EntryCalculation count = preview.Calculation;
        Assert.Multiple(() =>
        {
            Assert.That((count.Lots, count.Quantity, count.Value, count.Currency, count.Leverage), Is.EqualTo(((long?)3L, 30m, 9201.00m, "RUB", 1)));
            Assert.That(decimal.Round(count.StopDistance!.Value * 100, 2), Is.EqualTo(-2.18m));
            Assert.That(decimal.Round(count.TargetDistance!.Value * 100, 2), Is.EqualTo(3.68m));
            Assert.That(count.LossAtStop, Is.LessThan(0m));
            Assert.That(count.ProfitAtTarget, Is.GreaterThan(0m));
            Assert.That(count.Passed, Is.True, string.Join("; ", count.Checks.Where(check => !check.Passed).Select(check => check.Text)));
        });
    }

    // Spec idea-trades «Меньше лота».
    [Test]
    public async Task Less_than_a_lot_is_refused_with_the_price_of_a_lot()
    {
        await Start();
        _broker.Prices[Uid] = 5400m;
        Idea idea = await Idea(entry: 5400, stop: 5300, target: 5600);

        EntryPreviewInternal preview = await Send(new PreviewEntryQuery(idea.Id, null, 2000m));

        Assert.That(Failed(preview, "minimum"), Is.EqualTo("Сумма меньше одного лота, лот стоит 54 000 ₽"));
    }

    // Spec idea-trades «Вечерняя сессия», «Выходной», «Аукцион закрытия».
    [TestCase(2026, 12, 1, 20, 30, "Основная сессия закрыта, откроется завтра в 10:00")]
    [TestCase(2026, 12, 5, 12, 0, "Основная сессия закрыта, откроется в понедельник в 10:00")]
    [TestCase(2026, 12, 1, 18, 57, "Основная сессия закрыта, откроется завтра в 10:00")]
    public async Task Outside_the_continuous_trading_of_the_main_session_the_entry_is_refused_with_the_open(int year, int month, int day, int hour, int minute, string reason)
    {
        await Start(MoexDays.Msk(year, month, day, hour, minute));
        Idea idea = await Idea();

        TradeEntryRefusedException? refused = Assert.ThrowsAsync<TradeEntryRefusedException>(() => Send(new OpenTradeCommand(idea.Id, null, 10000m)));

        Assert.That(refused!.Failed.Single(check => check.Code == "session").Text, Is.EqualTo(reason));
    }

    // Spec idea-trades «Торги акцией остановлены».
    [Test]
    public async Task A_share_without_market_orders_now_is_refused()
    {
        await Start();
        _broker.Statuses[Uid] = new ShareTradingStatus(false, true, false);
        Idea idea = await Idea();

        EntryPreviewInternal preview = await Send(new PreviewEntryQuery(idea.Id, null, 10000m));

        Assert.That(Failed(preview, "pair"), Is.EqualTo("Акция сейчас не торгуется по рынку"));
    }

    // Spec idea-trades «Срок через ночь».
    [Test]
    public async Task The_end_of_an_idea_of_four_hours_at_17_00_counted_at_17_30_is_tomorrow_at_12_05()
    {
        await Start(MoexDays.Msk(2026, 12, 1, 17, 30));
        Idea idea = await Idea(moment: MoexDays.Msk(2026, 12, 1, 17));

        EntryPreviewInternal preview = await Send(new PreviewEntryQuery(idea.Id, null, 10000m));

        Assert.That((preview.Calculation.Until, preview.Calculation.UntilKnown), Is.EqualTo((MoexDays.Msk(2026, 12, 2, 12, 5), true)));
    }

    // Spec idea-trades «Конец срока ещё неизвестен».
    [Test]
    public async Task An_end_past_the_known_days_tells_the_trading_time_left_and_the_entry_goes()
    {
        var today = new DateOnly(2026, 12, 1);
        await Start(calendar: MoexDays.Calendar(today.AddDays(-7), today.AddDays(2)));
        Idea idea = await Idea(after: TimeSpan.FromHours(30));

        EntryPreviewInternal preview = await Send(new PreviewEntryQuery(idea.Id, null, 10000m));

        Assert.Multiple(() =>
        {
            Assert.That(preview.Calculation.UntilKnown, Is.False);
            Assert.That(preview.Calculation.TradingLeft, Is.EqualTo(TimeSpan.FromHours(30) - TimeSpan.FromMinutes(10)));
            Assert.That(preview.Calculation.Checks.Single(check => check.Code == "time").Passed, Is.True);
        });
    }

    // Spec trade-risk «Запас в торговом времени».
    [Test]
    public async Task The_margin_before_the_end_is_counted_in_trading_time()
    {
        // The session closes at 18:55 with its trading time; the end of the idea is tomorrow at 10:02.
        var closesAt1855 = new TradingCalendar(MoexDays.Weekdays(new DateOnly(2026, 11, 16), new DateOnly(2026, 12, 31), auctionEnd: "18:55"));
        await Start(MoexDays.Msk(2026, 12, 1, 18, 53), ShareLimits with { ExpiryMargin = TimeSpan.FromMinutes(5) }, calendar: closesAt1855);
        Idea idea = await Idea(moment: MoexDays.Msk(2026, 12, 1, 14, 51), after: TimeSpan.FromHours(4) + TimeSpan.FromMinutes(4) + TimeSpan.FromMinutes(2));

        EntryPreviewInternal preview = await Send(new PreviewEntryQuery(idea.Id, null, 10000m));

        Assert.That(Failed(preview, "time"), Is.EqualTo("До срока идеи меньше 5 минут торгового времени"));
    }

    // Spec idea-trades «Расчёт шорта», «Шорт разрешён».
    [Test]
    public async Task The_count_of_a_short_names_its_three_checks()
    {
        await Start();
        _broker.ShortLots = 40;
        Idea idea = await Idea(side: EntrySide.Short, stop: 316.00, target: 296.00);

        EntryPreviewInternal preview = await Send(new PreviewEntryQuery(idea.Id, null, 10000m));

        Assert.That(preview.Calculation.Checks.Where(check => check.Code is "shortAllowed" or "margin" or "shortLots").Select(check => (check.Passed, check.Text)), Is.EqualTo(new[]
        {
            (true, "Шорт разрешён по акции"),
            (true, "Маржинальная торговля включена"),
            (true, "Брокер даёт продать 40 лотов")
        }));
    }

    // Spec idea-trades «Шорт по акции запрещён», «Маржинальная торговля выключена», «Брокер не даёт столько лотов», «Шорты
    // выключены на сервере».
    [Test]
    public async Task A_short_is_refused_by_the_share_the_margin_the_lots_and_the_switch()
    {
        await Start(shorts: false);
        _broker.ShortLots = 2;
        _reader.Margin(MarginTrading.Disabled);
        Idea idea = await Idea("GAZP", Gazp, side: EntrySide.Short, stop: 316.00, target: 296.00);

        EntryPreviewInternal preview = await Send(new PreviewEntryQuery(idea.Id, null, 10000m));

        Assert.Multiple(() =>
        {
            Assert.That(Failed(preview, "shorts"), Is.EqualTo("Шорты по акциям выключены на сервере"));
            Assert.That(Failed(preview, "shortAllowed"), Is.EqualTo("Брокер не даёт шортить эту акцию"));
            Assert.That(Failed(preview, "margin"), Is.EqualTo("На счёте выключена маржинальная торговля, включите её у брокера"));
            Assert.That(Failed(preview, "shortLots"), Is.EqualTo("Брокер даёт продать в шорт 2 лота, нужно 3"));
        });
    }

    // Spec trade-risk «Рублей не хватает», «Рубли заблокированы заявками», «Идёт пересчёт лимитов».
    [Test]
    public async Task A_long_needs_the_free_roubles_and_waits_out_a_recount_of_the_limits()
    {
        await Start();
        _reader.Free(new TInvestFree(8000m));
        Idea idea = await Idea();

        EntryPreviewInternal short_of_money = await Send(new PreviewEntryQuery(idea.Id, null, 10000m));
        _reader.Free(TInvestFree.LimitsLoading);
        _time.Advance(TimeSpan.FromSeconds(6));
        EntryPreviewInternal recount = await Send(new PreviewEntryQuery(idea.Id, null, 10000m));

        Assert.That(Failed(short_of_money, "free"), Is.EqualTo("Свободных рублей не хватает: свободно 8 000 ₽, а нужно около 9 210"));
        Assert.That(Failed(recount, "free"), Is.EqualTo("Брокер пересчитывает лимиты счёта, повторите через минуту"));
    }

    // Spec trade-risk «Токен стал только чтением».
    [Test]
    public async Task A_token_that_only_reads_cannot_enter()
    {
        await Start();
        _reader.Accounts(Token, FakeTInvestReader.Broker(access: BrokerAccess.ReadOnly));
        Idea idea = await Idea();

        TradeEntryRefusedException? refused = Assert.ThrowsAsync<TradeEntryRefusedException>(() => Send(new OpenTradeCommand(idea.Id, null, 10000m)));

        Assert.That(refused!.Failed.Single(check => check.Code == "key").Text, Is.EqualTo("Токен аккаунта не может торговать: доступ к счёту не полный"));
    }

    // Spec exchange-accounts «Идея акции и аккаунт Bybit».
    [Test]
    public async Task An_account_of_Bybit_does_not_enter_an_idea_of_a_share()
    {
        await Start();
        ExchangeAccount bybit = await TradeBench.AddAccount(_services, "Основной", "key-main", 104857321);
        Idea idea = await Idea();

        TradeEntryRefusedException? refused = Assert.ThrowsAsync<TradeEntryRefusedException>(() => Send(new OpenTradeCommand(idea.Id, bybit.Id, 10000m)));

        Assert.That(refused!.Failed.Single(check => check.Code == "key").Text, Is.EqualTo("Аккаунт «Основной» — Bybit, а SBER торгуется через Т-Инвест"));
        Assert.That((await _services.GetRequiredService<ITradeRepository>().CountsAsync(MarketExchange.TInvest, CancellationToken.None)).Open, Is.Zero);
    }

    // Spec trade-risk «Задан только набор Bybit»: the set of T-Invest empty refuses with the limits of T-Invest.
    [Test]
    public async Task Without_the_set_of_T_Invest_the_entry_names_its_limits()
    {
        await Start(limits: TradeSettings.Empty);
        Idea idea = await Idea();

        EntryPreviewInternal preview = await Send(new PreviewEntryQuery(idea.Id, null, 10000m));

        Assert.That(Failed(preview, "limits"), Does.StartWith("Задайте пределы Т-Инвест в разделе «Риск»:").And.Contain("комиссия брокера"));
    }

    // Task 7.3: two entries in a row do not pass the limit of the open trades of T-Invest; the switch off refuses the entry.
    [Test]
    public async Task Two_entries_in_a_row_keep_the_limits_of_T_Invest_and_the_switch_off_refuses()
    {
        await Start(limits: ShareLimits with { MaxOpenTrades = 1 });
        Idea sber = await Idea();
        Idea gazp = await Idea("GAZP", Gazp with { ShortEnabled = true });
        await Send(new OpenTradeCommand(sber.Id, null, 10000m));

        TradeEntryRefusedException? second = Assert.ThrowsAsync<TradeEntryRefusedException>(() => Send(new OpenTradeCommand(gazp.Id, null, 10000m)));
        await Start(enabled: false);
        Idea off = await Idea();
        TradeEntryRefusedException? closed = Assert.ThrowsAsync<TradeEntryRefusedException>(() => Send(new OpenTradeCommand(off.Id, null, 10000m)));

        Assert.That(second!.Failed.Select(check => check.Code), Does.Contain("open"));
        Assert.That(closed!.Failed.Single(check => check.Code == "switch").Text, Is.EqualTo("Торговля по акциям выключена на сервере"));
    }

    // Spec idea-trades «Акция без плеча», «Аккаунт Т-Инвест»: no leverage and no margin mode of Bybit in the count of a share.
    [Test]
    public async Task A_share_has_no_leverage_and_no_margin_mode_of_Bybit()
    {
        await Start();
        Idea idea = await Idea();

        EntryPreviewInternal preview = await Send(new PreviewEntryQuery(idea.Id, null, 10000m));

        Assert.That(preview.Calculation.Leverage, Is.EqualTo(1));
        Assert.That(preview.Calculation.Checks.Select(check => check.Code), Has.None.EqualTo("leverage").And.None.EqualTo("oneWay").And.None.EqualTo("liquidation"));
    }

    // Spec trade-risk «Подсказка совпала», «Подсказка расходится», «Брокер не ответил на подсказку»; task 9.3: nothing is
    // placed and the rate saved does not change.
    [Test]
    public async Task The_probe_of_the_fee_tells_the_rate_of_the_broker_marks_a_difference_and_places_nothing()
    {
        await Start();
        Catalog.Known["SBER"] = Sber;

        FeeProbeInternal same = await Send(new ProbeFeeQuery());
        _broker.FeeRate = 0.003m;
        FeeProbeInternal differs = await Send(new ProbeFeeQuery());
        _broker.Fault = call => call == nameof(MemoryBroker.FeeRateAsync) ? new ExchangeUnavailableException("T-Invest is unavailable: DeadlineExceeded") : null;
        FeeProbeInternal silent = await Send(new ProbeFeeQuery());

        Assert.Multiple(async () =>
        {
            Assert.That(same, Is.EqualTo(new FeeProbeInternal(0.05m, 0.05m, false, null)));
            Assert.That(differs, Is.EqualTo(new FeeProbeInternal(0.3m, 0.05m, true, null)));
            Assert.That((silent.Percent, silent.Saved, silent.Problem), Is.EqualTo(((decimal?)null, (decimal?)0.05m, "Брокер не ответил на подсказку: T-Invest is unavailable: DeadlineExceeded")));
            Assert.That(_broker.Orders(), Is.Empty);
            Assert.That((await _services.GetRequiredService<ITradeSettingsRepository>().GetAsync(MarketExchange.TInvest, CancellationToken.None)).FeePercent, Is.EqualTo(0.05m));
        });
    }

    private static readonly TradeSettings ShareLimits = new TradeSettings
    {
        MaxAmount = 20000m,
        MaxOpenTrades = 5,
        MaxTotalAmount = 100000m,
        MaxLossPercent = 3m,
        MaxDayLoss = 5000m,
        FeePercent = 0.05m
    };

    private async Task Start(DateTimeOffset? now = null, TradeSettings? limits = null, bool enabled = true, bool shorts = true, TradingCalendar? calendar = null)
    {
        if (_services is not null)
        {
            await _services.DisposeAsync();
        }

        await BenchDatabase.Reset();
        _time = new FakeTimeProvider(now ?? MoexDays.Msk(2026, 12, 1, 12));
        _broker = new MemoryBroker(_time);
        _broker.Prices[Uid] = 306.70m;
        _broker.Prices["gazp-uid"] = 306.70m;
        _reader = new FakeTInvestReader().Free(new TInvestFree(15000m));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(BenchDatabase.Settings(BenchDatabase.ConnectionString));
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton<ITInvestAccountReader>(_reader);
        services.AddSingleton<IShareBroker>(_broker);
        services.AddSingleton<IShareBrokerStream>(_broker);
        services.AddSingleton<ISharePriceStream>(_broker);
        services.AddSingleton<IInstrumentCatalog>(new Catalog());
        services.AddSingleton<ITradingCalendarProvider>(new Calendars(calendar ?? MoexDays.Calendar(new DateOnly(2026, 11, 16), new DateOnly(2026, 12, 31))));
        services.AddSingleton(new TInvestTrading { Enabled = enabled, Shorts = shorts });
        _services = services.BuildServiceProvider();
        _account = new ExchangeAccount(Guid.NewGuid(), "Акции", null, null, DateTimeOffset.UtcNow, Exchange: MarketExchange.TInvest, BrokerAccount: FakeTInvestReader.DefaultAccount);
        await _services.GetRequiredService<IExchangeAccountRepository>().AddAsync(_account, _services.GetRequiredService<ISecretProtector>().Protect(_account.Id, Token), CancellationToken.None);
        await _services.GetRequiredService<ITradeSettingsRepository>().SaveAsync(MarketExchange.TInvest, limits ?? ShareLimits, CancellationToken.None);
        await _services.GetRequiredService<ITraderLeaseRepository>().TakeAsync("trader-1", TimeSpan.FromHours(1), CancellationToken.None);
    }

    private async Task<Idea> Idea(string symbol = "SBER", ShareTerms? terms = null, EntrySide side = EntrySide.Long, double entry = 306.70, double? stop = 298.00, double? target = 318.00, DateTimeOffset? moment = null, TimeSpan? after = null)
    {
        Catalog.Known[symbol] = terms ?? Sber;
        double direction = side == EntrySide.Long ? 1 : -1;
        var idea = new Idea
        {
            Id = Guid.NewGuid(),
            StrategyId = Guid.NewGuid(),
            StrategyName = "breakout-long",
            StrategyVersion = 7,
            Timeframe = TimeSpan.FromHours(1),
            Symbol = symbol,
            Exchange = MarketExchange.TInvest,
            Side = side,
            Moment = moment ?? _time.GetUtcNow().AddMinutes(-10),
            Size = 10_000,
            After = after ?? TimeSpan.FromHours(4),
            CandleClose = (decimal)entry,
            Stop = stop is { } s ? (1 - s / entry) * direction : null,
            Target = target is { } t ? (t / entry - 1) * direction : null
        };
        await _services.GetRequiredService<IIdeaRepository>().AddAsync(idea, CancellationToken.None);
        return idea;
    }

    private Task<T> Send<T>(IRequest<T> request)
    {
        return _services.GetRequiredService<ISender>().Send(request);
    }

    private static string Failed(EntryPreviewInternal preview, string code)
    {
        EntryCheck check = preview.Calculation.Checks.Single(found => found.Code == code);
        Assert.That(check.Passed, Is.False, check.Text);
        return check.Text;
    }

    private sealed class Catalog : IInstrumentCatalog
    {
        public static Dictionary<string, ShareTerms> Known { get; } = [];

        public Task<IReadOnlyList<Instrument>> LinearUsdtPerpetuals(CancellationToken cancellation)
        {
            return Task.FromResult<IReadOnlyList<Instrument>>([]);
        }

        public Task<IReadOnlyList<Instrument>> Shares(IReadOnlyCollection<string> pairs, CancellationToken cancellation)
        {
            return Task.FromResult<IReadOnlyList<Instrument>>([.. Known.Select(pair => Instrument.ShareOf(pair.Value.Uid, pair.Key, pair.Value))]);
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
