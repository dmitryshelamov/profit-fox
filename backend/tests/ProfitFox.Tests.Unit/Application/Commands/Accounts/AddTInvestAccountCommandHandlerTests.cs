using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Commands.Accounts.AddTInvestAccount;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts.Enums;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Tests.Shared.Fakes.Exchange;

namespace ProfitFox.Tests.Unit.Application.Commands.Accounts;

/// <summary>
///     Change add-tinvest-accounts, task 4.2 (design.md, decision 3): the order «поля → счета токена → правила счёта →
///     маржинальная торговля → тариф → шифрование → запись» — spec exchange-accounts «Аккаунт добавлен», «Пустой токен»,
///     «Счёта у токена нет», «Доступ забрали между шагами», «Т-Инвест недоступен», «Маржинальная включена», «Маржинальная
///     выключена», «Ответ непонятен», «Т-Инвест не ответил при добавлении», «Тот же счёт другим токеном», «Имя занято аккаунтом
///     другой биржи»; the moment of the addition to the microsecond.
/// </summary>
public sealed class AddTInvestAccountCommandHandlerTests
{
    private const string Token = "t.token-value";
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 11, 29, 10, 15, 0, TimeSpan.Zero);
    private MemoryExchangeAccountRepository _accounts = null!;
    private FakeTInvestReader _tinvest = null!;
    private FakeSecretProtector _protector = null!;
    private FakeTimeProvider _time = null!;

    [SetUp]
    public void Fakes()
    {
        _accounts = new MemoryExchangeAccountRepository();
        _tinvest = new FakeTInvestReader().Tariff("trader");
        _protector = new FakeSecretProtector();
        _time = new FakeTimeProvider(Now);
    }

    // Spec «Аккаунт добавлен».
    [Test]
    public async Task A_suitable_account_is_added_with_its_number_name_margin_trading_tariff_and_the_token_encrypted_for_it()
    {
        ExchangeAccount account = await Handle(new AddTInvestAccountCommand("  Акции ", $" {Token} ", " 2000123456 "));

        Assert.That(account, Is.EqualTo(new ExchangeAccount(
            account.Id, "Акции", null, null, Now, ExchangeAccount.MarginEnabled,
            Exchange: Exchange.TInvest, BrokerAccount: "2000123456", BrokerAccountName: "Брокерский счёт", Tariff: "trader")));
        Assert.That(await _accounts.AllAsync(CancellationToken.None), Is.EqualTo(new[] { account }));
        Assert.That(_tinvest.Calls, Is.EqualTo(new[] { ("accounts", Token, (string?)null), ("margin", Token, "2000123456"), ("tariff", Token, null) }));
        Assert.That(_protector.Reveal(account.Id, _accounts.Kept(account.Id)), Is.EqualTo(Token));
    }

    // Spec «Пустой токен».
    [Test]
    public void An_account_without_a_token_is_refused_at_the_token_without_a_call_of_T_Invest()
    {
        AccountRequestException refused = Assert.ThrowsAsync<AccountRequestException>(() => Handle(new AddTInvestAccountCommand("Акции", " ", "2000123456")))!;

        Assert.That(refused.Problems.Select(problem => problem.Field), Is.EqualTo(new[] { "token" }));
        Assert.That(_tinvest.Calls, Is.Empty);
        Assert.That(_accounts.Writes, Is.Zero);
    }

    // Spec «Счёта у токена нет».
    [Test]
    public void An_account_the_token_does_not_see_is_refused_at_the_account()
    {
        AccountRequestException refused = Assert.ThrowsAsync<AccountRequestException>(() => Handle(new AddTInvestAccountCommand("Акции", Token, "2000999999")))!;

        Assert.That(refused.Problems.Single(), Is.EqualTo(new AccountProblem("UnknownBrokerAccount", "токен не видит счёт 2000999999", "brokerAccount")));
        Assert.That(_accounts.Writes, Is.Zero);
    }

    // Spec «Доступ забрали между шагами».
    [Test]
    public void An_account_the_token_only_reads_now_is_refused_at_the_token_and_not_saved()
    {
        _tinvest.Accounts(Token, FakeTInvestReader.Broker(access: BrokerAccess.ReadOnly));

        AccountRequestException refused = Assert.ThrowsAsync<AccountRequestException>(() => Handle(new AddTInvestAccountCommand("Акции", Token, "2000123456")))!;

        Assert.That(refused.Problems.Single(), Is.EqualTo(new AccountProblem("TokenCannotTrade", "токен не может торговать: нужен полный доступ", "token")));
        Assert.That(_tinvest.Calls.Select(call => call.Call), Is.EqualTo(new[] { "accounts" }));
        Assert.That(_accounts.Writes, Is.Zero);
    }

    [Test]
    public void An_iis_is_refused_at_the_account()
    {
        _tinvest.Accounts(Token, new BrokerAccountInfo("2000654321", "ИИС", BrokerAccountKind.Iis, BrokerAccountStatus.Open, BrokerAccess.Full));

        AccountRequestException refused = Assert.ThrowsAsync<AccountRequestException>(() => Handle(new AddTInvestAccountCommand("Акции", Token, "2000654321")))!;

        Assert.That(refused.Problems.Single().Code, Is.EqualTo("NotBrokerAccount"));
    }

    // Spec «Т-Инвест недоступен», «Т-Инвест не ответил при добавлении», and the tariff that did not come.
    [Test]
    public void A_broker_that_did_not_answer_at_any_call_saves_nothing()
    {
        _tinvest.Accounts(Token, new ExchangeUnavailableException("T-Invest is unavailable"));
        Assert.ThrowsAsync<ExchangeUnavailableException>(() => Handle(new AddTInvestAccountCommand("Акции", Token, "2000123456")));

        _tinvest.Accounts(Token, FakeTInvestReader.Broker()).Margin(new ExchangeUnavailableException("T-Invest is unavailable"));
        Assert.ThrowsAsync<ExchangeUnavailableException>(() => Handle(new AddTInvestAccountCommand("Акции", Token, "2000123456")));

        _tinvest.Margin(MarginTrading.Enabled).Tariff(new ExchangeUnavailableException("T-Invest is unavailable"));
        Assert.ThrowsAsync<ExchangeUnavailableException>(() => Handle(new AddTInvestAccountCommand("Акции", Token, "2000123456")));

        Assert.That(_accounts.Writes, Is.Zero);
    }

    // Spec «Маржинальная включена», «Маржинальная выключена», «Ответ непонятен».
    [TestCase(MarginTrading.Enabled, ExchangeAccount.MarginEnabled)]
    [TestCase(MarginTrading.Disabled, ExchangeAccount.MarginDisabled)]
    [TestCase(MarginTrading.Unknown, null)]
    public async Task The_margin_trading_is_kept_with_the_account(MarginTrading margin, string? kept)
    {
        _tinvest.Margin(margin);

        ExchangeAccount account = await Handle(new AddTInvestAccountCommand("Акции", Token, "2000123456"));

        Assert.That(account.MarginMode, Is.EqualTo(kept));
        Assert.That((await _accounts.FindAsync(account.Id, CancellationToken.None))!.MarginMode, Is.EqualTo(kept));
    }

    // Spec «Тот же счёт другим токеном».
    [Test]
    public async Task An_account_at_the_broker_already_added_is_refused_with_the_name_it_was_added_under()
    {
        await Handle(new AddTInvestAccountCommand("Акции", Token, "2000123456"));

        AccountRequestException refused = Assert.ThrowsAsync<AccountRequestException>(() => Handle(new AddTInvestAccountCommand("Другой", "t.other-token", "2000123456")))!;

        Assert.That(refused.Problems.Single(), Is.EqualTo(new AccountProblem("TakenAccount", "этот счёт Т-Инвест уже добавлен под именем «Акции»", "brokerAccount")));
    }

    // Spec «Два счёта одного токена».
    [Test]
    public async Task Two_accounts_of_one_token_are_two_accounts_each_with_its_own_copy_of_the_token()
    {
        _tinvest.Accounts(Token, FakeTInvestReader.Broker(), FakeTInvestReader.Broker("2000777777", "Второй счёт"));

        ExchangeAccount first = await Handle(new AddTInvestAccountCommand("Акции", Token, "2000123456"));
        ExchangeAccount second = await Handle(new AddTInvestAccountCommand("Акции 2", Token, "2000777777"));

        Assert.That((await _accounts.AllAsync(CancellationToken.None)).Select(account => account.BrokerAccount), Is.EqualTo(new[] { "2000123456", "2000777777" }));
        Assert.That(_accounts.Kept(first.Id).Nonce, Is.Not.EqualTo(_accounts.Kept(second.Id).Nonce), "each is encrypted for its own account");
        Assert.That(second.BrokerAccountName, Is.EqualTo("Второй счёт"));
    }

    // Spec «Имя занято аккаунтом другой биржи».
    [Test]
    public async Task A_name_an_account_of_Bybit_has_is_refused_at_the_name()
    {
        var main = new ExchangeAccount(Guid.NewGuid(), "Основной", 104857321, "key-main", Now);
        await _accounts.AddAsync(main, _protector.Protect(main.Id, "secret"), CancellationToken.None);

        AccountRequestException refused = Assert.ThrowsAsync<AccountRequestException>(() => Handle(new AddTInvestAccountCommand("основной", Token, "2000123456")))!;

        Assert.That(refused.Problems.Single(), Is.EqualTo(new AccountProblem("TakenName", "аккаунт «основной» уже есть", "name")));
    }

    // The clock of Linux gives 100 ns; the database keeps microseconds, and the answer is the moment it reads back.
    [Test]
    public async Task The_moment_of_the_addition_is_cut_to_the_microsecond()
    {
        _time.SetUtcNow(Now.AddTicks(1234567));

        ExchangeAccount account = await Handle(new AddTInvestAccountCommand("Акции", Token, "2000123456"));

        Assert.That(account.CreatedAt, Is.EqualTo(Now.AddTicks(1234560)));
    }

    // Second round of the review, finding 7: «Сохранить» with a token that cannot go into a header asks nobody and saves
    // nothing.
    [TestCase("t.abc def")]
    [TestCase("t.abc\ndef")]
    [TestCase("t.токен")]
    public async Task A_token_of_another_format_is_refused_at_the_token_without_a_call_of_T_Invest(string token)
    {
        AccountRequestException refused = Assert.ThrowsAsync<AccountRequestException>(() => Handle(new AddTInvestAccountCommand("Акции", token, "2000123456")))!;

        Assert.That((refused.Problems.Single().Code, refused.Problems.Single().Field), Is.EqualTo(("InvalidToken", (string?)"token")));
        Assert.That(_tinvest.Calls, Is.Empty);
        Assert.That(await _accounts.AllAsync(CancellationToken.None), Is.Empty);
    }

    private Task<ExchangeAccount> Handle(AddTInvestAccountCommand command)
    {
        return new AddTInvestAccountCommandHandler(_accounts, new Lazy<ITInvestAccountReader>(() => _tinvest), _protector, _time).Handle(command, CancellationToken.None);
    }
}
