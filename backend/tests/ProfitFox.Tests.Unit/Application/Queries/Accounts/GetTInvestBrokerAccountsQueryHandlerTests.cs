using ProfitFox.Application.Contracts.Accounts;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Queries.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts.Enums;
using ProfitFox.Tests.Shared.Fakes.Exchange;

namespace ProfitFox.Tests.Unit.Application.Queries.Accounts;

/// <summary>
///     Change add-tinvest-accounts, task 4.1 (design.md, decision 3): the accounts of a token of T-Invest — spec
///     exchange-accounts «Два счёта», «Токен только для чтения», «Токен не принят», «Т-Инвест недоступен»; nothing is kept.
/// </summary>
public sealed class GetTInvestBrokerAccountsQueryHandlerTests
{
    private const string Token = "t.token-value";
    private FakeTInvestReader _tinvest = null!;

    [SetUp]
    public void Fake()
    {
        _tinvest = new FakeTInvestReader();
    }

    // Spec «Два счёта».
    [Test]
    public async Task Both_accounts_are_named_the_broker_one_suitable_and_the_iis_not()
    {
        var iis = new BrokerAccountInfo("2000654321", "ИИС", BrokerAccountKind.Iis, BrokerAccountStatus.Open, BrokerAccess.Full);
        _tinvest.Accounts(Token, FakeTInvestReader.Broker(), iis);

        IReadOnlyList<BrokerAccountInternal> accounts = await Handle($"  {Token} ");

        Assert.That(accounts.Select(account => (account.Account.Id, account.Suitable, account.Refusal?.Reason)), Is.EqualTo(new[]
        {
            ("2000123456", true, (string?)null),
            ("2000654321", false, "нужен брокерский счёт, это ИИС")
        }));
        Assert.That(_tinvest.Calls, Is.EqualTo(new[] { ("accounts", Token, (string?)null) }), "the token without its spaces, only to T-Invest");
    }

    // Spec «Токен только для чтения».
    [Test]
    public async Task An_account_of_a_read_only_token_is_named_and_not_suitable()
    {
        _tinvest.Accounts(Token, FakeTInvestReader.Broker(access: BrokerAccess.ReadOnly));

        BrokerAccountInternal account = (await Handle(Token)).Single();

        Assert.That(account.Suitable, Is.False);
        Assert.That(account.Refusal, Is.EqualTo(new AccountProblem("TokenCannotTrade", "токен не может торговать: нужен полный доступ", "token")));
    }

    [Test]
    public void No_token_is_refused_at_the_token_without_a_call_of_T_Invest()
    {
        AccountRequestException refused = Assert.ThrowsAsync<AccountRequestException>(() => Handle("  "))!;

        Assert.That(refused.Problems.Single(), Is.EqualTo(new AccountProblem("Required", "нужен токен", "token")));
        Assert.That(_tinvest.Calls, Is.Empty);
    }

    // Second round of the review, finding 7: «Найти счета» with a token that cannot go into a header asks nobody.
    [TestCase("t.abc def")]
    [TestCase("t.abc\ndef")]
    [TestCase("t.токен")]
    public void A_token_of_another_format_is_refused_at_the_token_without_a_call_of_T_Invest(string token)
    {
        AccountRequestException refused = Assert.ThrowsAsync<AccountRequestException>(() => Handle(token))!;

        Assert.That((refused.Problems.Single().Code, refused.Problems.Single().Field), Is.EqualTo(("InvalidToken", (string?)"token")));
        Assert.That(_tinvest.Calls, Is.Empty);
    }

    // Spec «Токен не принят», «Т-Инвест недоступен».
    [Test]
    public void A_token_T_Invest_rejects_and_a_broker_that_does_not_answer_are_told()
    {
        _tinvest.Accounts(Token, new ExchangeKeyRejectedException("Т-Инвест не принимает токен (код 40003)"));
        Assert.That(Assert.ThrowsAsync<ExchangeKeyRejectedException>(() => Handle(Token))!.Message, Is.EqualTo("Т-Инвест не принимает токен (код 40003)"));

        _tinvest.Accounts(Token, new ExchangeUnavailableException("T-Invest is unavailable"));
        Assert.ThrowsAsync<ExchangeUnavailableException>(() => Handle(Token));
    }

    private Task<IReadOnlyList<BrokerAccountInternal>> Handle(string token)
    {
        return new GetTInvestBrokerAccountsQueryHandler(new Lazy<ITInvestAccountReader>(() => _tinvest)).Handle(new GetTInvestBrokerAccountsQuery(token), CancellationToken.None);
    }
}
