using System.Security.Cryptography;

using ProfitFox.Application.Contracts.Accounts;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Queries.Accounts;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts.Enums;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Tests.Shared.Fakes.Exchange;
using ProfitFox.Tests.Unit.Application.Commands.Accounts;

namespace ProfitFox.Tests.Unit.Application.Queries.Accounts;

/// <summary>
///     Change add-tinvest-accounts, task 4.3 (design.md, decision 3): «Показать» of an account of T-Invest — spec
///     exchange-accounts «Рубли показаны», «Тариф рядом», «Идёт пересчёт лимитов», «Токен отозван», «Доступ стал только
///     чтением», «Включили у брокера»; Bybit is not asked for it, and T-Invest not for an account of Bybit.
/// </summary>
public sealed class GetTInvestBalanceQueryHandlerTests
{
    private const string Token = "t.token-value";
    private static readonly DateTimeOffset Added = new DateTimeOffset(2026, 11, 29, 10, 15, 0, TimeSpan.Zero);

    private readonly ExchangeAccount _stocks = new ExchangeAccount(
        Guid.NewGuid(), "Акции", null, null, Added, ExchangeAccount.MarginDisabled, Exchange: Exchange.TInvest, BrokerAccount: "2000123456", BrokerAccountName: "Брокерский счёт", Tariff: "investor");

    private readonly ExchangeAccount _main = new ExchangeAccount(Guid.NewGuid(), "Основной", 104857321, "key-main", Added);
    private MemoryExchangeAccountRepository _accounts = null!;
    private FakeKeyInspector _bybit = null!;
    private FakeTInvestReader _tinvest = null!;
    private FakeSecretProtector _protector = null!;

    [SetUp]
    public async Task Accounts()
    {
        _accounts = new MemoryExchangeAccountRepository();
        _bybit = new FakeKeyInspector();
        _tinvest = new FakeTInvestReader().Margin(MarginTrading.Disabled).Tariff("investor");
        _protector = new FakeSecretProtector();
        await _accounts.AddAsync(_stocks, _protector.Protect(_stocks.Id, Token), CancellationToken.None);
        await _accounts.AddAsync(_main, _protector.Protect(_main.Id, "secret-main"), CancellationToken.None);
    }

    // Spec «Рубли показаны».
    [Test]
    public async Task The_free_roubles_are_read_with_the_decrypted_token_and_not_written()
    {
        _tinvest.Free(new TInvestFree(150000.50m));

        AccountBalanceInternal balance = await Balance(_stocks.Id);

        Assert.That(balance, Is.EqualTo(new AccountBalanceInternal(150000.50m, ExchangeAccount.MarginDisabled, "RUB", "investor", true)));
        Assert.That((balance.Read, balance.NotRead), Is.EqualTo((true, (string?)null)));
        Assert.That(_tinvest.Calls, Is.EqualTo(new[] { ("accounts", Token, (string?)null), ("free", Token, "2000123456"), ("margin", Token, "2000123456"), ("tariff", Token, null) }));
        Assert.That(_bybit.Calls, Is.Empty);
        Assert.That(_accounts.Writes, Is.EqualTo(4), "the two additions, the margin trading and the tariff, no balance");
    }

    // Spec «Тариф рядом».
    [Test]
    public async Task The_tariff_comes_with_the_balance_and_is_kept()
    {
        _tinvest.Tariff("trader");

        AccountBalanceInternal balance = await Balance(_stocks.Id);

        Assert.That(balance.Tariff, Is.EqualTo("trader"));
        Assert.That((await _accounts.FindAsync(_stocks.Id, CancellationToken.None))!.Tariff, Is.EqualTo("trader"));
    }

    // Spec «Включили у брокера».
    [Test]
    public async Task The_margin_trading_turned_on_at_the_broker_is_kept_in_place_of_the_one_before()
    {
        _tinvest.Margin(MarginTrading.Enabled);

        AccountBalanceInternal balance = await Balance(_stocks.Id);

        Assert.That(balance.MarginMode, Is.EqualTo(ExchangeAccount.MarginEnabled));
        Assert.That((await _accounts.FindAsync(_stocks.Id, CancellationToken.None))!.MarginMode, Is.EqualTo(ExchangeAccount.MarginEnabled));
    }

    // Spec «Идёт пересчёт лимитов».
    [Test]
    public void While_the_broker_counts_the_limits_the_answer_asks_to_repeat_and_has_no_number()
    {
        _tinvest.Free(TInvestFree.LimitsLoading);

        BalanceRecountingException refused = Assert.ThrowsAsync<BalanceRecountingException>(() => Balance(_stocks.Id))!;

        Assert.That(refused.Message, Is.EqualTo("Т-Инвест пересчитывает лимиты счёта: повторите запрос через минуту."));
    }

    // Spec «Токен отозван».
    [Test]
    public async Task A_token_T_Invest_rejects_tells_the_reason_and_the_account_stays()
    {
        _tinvest.Accounts(Token, new ExchangeKeyRejectedException("Т-Инвест не принимает токен (код 40003)"));

        Assert.That(Assert.ThrowsAsync<ExchangeKeyRejectedException>(() => Balance(_stocks.Id))!.Message, Is.EqualTo("Т-Инвест не принимает токен (код 40003)"));
        Assert.That(await _accounts.FindAsync(_stocks.Id, CancellationToken.None), Is.EqualTo(_stocks));
    }

    // Spec «Доступ стал только чтением».
    [Test]
    public async Task A_token_that_only_reads_now_gives_the_roubles_and_says_it_may_not_trade()
    {
        _tinvest.Accounts(Token, FakeTInvestReader.Broker(access: BrokerAccess.ReadOnly)).Free(new TInvestFree(10m));
        AccountBalanceInternal balance = await Balance(_stocks.Id);
        Assert.That((balance.Free, balance.Tradable, balance.Read), Is.EqualTo((10m, false, true)), "the roubles were read: the token only may not trade");

    }

    // Spec «Счёт пропал у токена» (second round of the review, finding 4): no call about an account the token does not see.
    // Third round, finding 4: the answer says that the balance was not read and why — its nought is no balance.
    [Test]
    public async Task An_account_the_token_no_longer_sees_is_answered_at_once_as_not_read_and_not_tradable_with_what_is_kept()
    {
        _tinvest.Accounts(Token, FakeTInvestReader.Broker("2000777777")).Free(new TInvestFree(10m)).Margin(MarginTrading.Enabled).Tariff("trader");

        AccountBalanceInternal balance = await Balance(_stocks.Id);

        Assert.That(balance, Is.EqualTo(new AccountBalanceInternal(0m, ExchangeAccount.MarginDisabled, "RUB", "investor", false, "Токен больше не видит счёт 2000123456")));
        Assert.That(balance.Read, Is.False);
        Assert.That(_tinvest.Calls, Is.EqualTo(new[] { ("accounts", Token, (string?)null) }));
        Assert.That(_accounts.Writes, Is.EqualTo(2), "the two additions: nothing is kept anew");
    }

    [Test]
    public void A_token_of_another_master_key_does_not_read_and_T_Invest_is_not_called()
    {
        _protector.Changed = true;

        SecretUnreadableException refused = Assert.ThrowsAsync<SecretUnreadableException>(() => Balance(_stocks.Id))!;

        Assert.That(refused.Exchange, Is.EqualTo(Exchange.TInvest));
        Assert.That(_tinvest.Calls, Is.Empty);
    }

    [Test]
    public async Task An_account_of_Bybit_is_read_at_Bybit_in_dollars_and_T_Invest_is_not_called()
    {
        _bybit.Free("key-main", 1250.40m);

        AccountBalanceInternal balance = await Balance(_main.Id);

        Assert.That((balance.Free, balance.Currency, balance.Tradable, balance.Tariff), Is.EqualTo((1250.40m, "USDT", true, (string?)null)));
        Assert.That((balance.Read, balance.NotRead), Is.EqualTo((true, (string?)null)), "the balance of Bybit is always read");
        Assert.That(_tinvest.Calls, Is.Empty);
    }

    // Second round of the review, finding 1: the reader of T-Invest is built only for an account of T-Invest, so a reader that
    // cannot be built — an unreadable root of its channel — breaks no account of Bybit.
    [Test]
    public async Task An_account_of_Bybit_is_read_without_building_the_reader_of_T_Invest()
    {
        _bybit.Free("key-main", 1250.40m);
        var broken = new Lazy<ITInvestAccountReader>(() => throw new CryptographicException("The root does not read."));

        AccountBalanceInternal balance = await new GetAccountBalanceQueryHandler(_accounts, _bybit, broken, _protector).Handle(new GetAccountBalanceQuery(_main.Id), CancellationToken.None);

        Assert.That(balance.Free, Is.EqualTo(1250.40m));
        Assert.That(broken.IsValueCreated, Is.False);
        Assert.That(() => new GetAccountBalanceQueryHandler(_accounts, _bybit, broken, _protector).Handle(new GetAccountBalanceQuery(_stocks.Id), CancellationToken.None), Throws.InstanceOf<CryptographicException>());
    }

    private Task<AccountBalanceInternal> Balance(Guid id)
    {
        return new GetAccountBalanceQueryHandler(_accounts, _bybit, new Lazy<ITInvestAccountReader>(() => _tinvest), _protector).Handle(new GetAccountBalanceQuery(id), CancellationToken.None);
    }
}
