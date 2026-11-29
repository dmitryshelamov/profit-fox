using ProfitFox.Domain.Services.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts.Enums;

namespace ProfitFox.Tests.Unit.Domain.Services.Accounts;

/// <summary>
///     Change add-tinvest-accounts, task 2.2 (design.md, decision 2): spec exchange-accounts «Счета токена Т-Инвест» — the
///     bench takes an open broker account the token has the full access to; the first broken rule in the order of the design
///     is the answer: not open, not a broker account — at the field of the account —, a token that may not trade — at the
///     field of the token.
/// </summary>
public sealed class TInvestAccountRulesTests
{
    private static readonly BrokerAccountInfo Broker = new BrokerAccountInfo("2000123456", "Брокерский счёт", BrokerAccountKind.Broker, BrokerAccountStatus.Open, BrokerAccess.Full);

    // Spec «Два счёта»: the broker account with the full access is taken, the individual investment account is not.
    [Test]
    public void An_open_broker_account_with_the_full_access_is_taken_and_an_iis_is_not()
    {
        BrokerAccountInfo iis = Broker with { Id = "2000654321", Name = "ИИС", Kind = BrokerAccountKind.Iis };

        Assert.That(TInvestAccountRules.Check(Broker), Is.Null);
        Assert.That(TInvestAccountRules.Check(iis), Is.EqualTo(new AccountProblem("NotBrokerAccount", "нужен брокерский счёт, это ИИС", "brokerAccount")));
    }

    [Test]
    public void An_invest_box_and_another_kind_are_not_broker_accounts()
    {
        Assert.That(TInvestAccountRules.Check(Broker with { Kind = BrokerAccountKind.InvestBox })!.Reason, Is.EqualTo("нужен брокерский счёт, это инвесткопилка"));
        Assert.That(TInvestAccountRules.Check(Broker with { Kind = BrokerAccountKind.Other })!.Reason, Is.EqualTo("нужен брокерский счёт"));
    }

    // Spec «Токен только для чтения».
    [TestCase(BrokerAccess.ReadOnly)]
    [TestCase(BrokerAccess.None)]
    public void A_token_that_only_reads_or_has_no_access_may_not_trade(BrokerAccess access)
    {
        Assert.That(TInvestAccountRules.Check(Broker with { Access = access }), Is.EqualTo(new AccountProblem("TokenCannotTrade", "токен не может торговать: нужен полный доступ", "token")));
    }

    // The closed account, and one being opened.
    [Test]
    public void A_closed_account_or_one_not_open_yet_is_refused()
    {
        Assert.That(TInvestAccountRules.Check(Broker with { Status = BrokerAccountStatus.Closed }), Is.EqualTo(new AccountProblem("AccountNotOpen", "счёт закрыт", "brokerAccount")));
        Assert.That(TInvestAccountRules.Check(Broker with { Status = BrokerAccountStatus.New })!.Reason, Is.EqualTo("счёт ещё не открыт"));
        Assert.That(TInvestAccountRules.Check(Broker with { Status = BrokerAccountStatus.Unknown })!.Code, Is.EqualTo("AccountNotOpen"));
    }

    [Test]
    public void With_several_rules_broken_the_first_of_the_order_is_the_answer()
    {
        BrokerAccountInfo all = Broker with { Status = BrokerAccountStatus.Closed, Kind = BrokerAccountKind.Iis, Access = BrokerAccess.ReadOnly };

        Assert.That(TInvestAccountRules.Check(all)!.Code, Is.EqualTo("AccountNotOpen"));
        Assert.That(TInvestAccountRules.Check(all with { Status = BrokerAccountStatus.Open })!.Code, Is.EqualTo("NotBrokerAccount"));
        Assert.That(TInvestAccountRules.Check(all with { Status = BrokerAccountStatus.Open, Kind = BrokerAccountKind.Broker })!.Code, Is.EqualTo("TokenCannotTrade"));
    }

    // Spec «Пустой токен»: the fields are checked before T-Invest is called, every problem at once.
    [Test]
    public void The_fields_need_a_name_a_token_and_an_account()
    {
        Assert.That(TInvestAccountRules.CheckFields("Акции", "t.token-value", "2000123456"), Is.Empty);
        Assert.That(
            TInvestAccountRules.CheckFields(" ", "  ", null),
            Is.EqualTo(new[]
            {
                new AccountProblem("Required", "нужно имя", "name"),
                new AccountProblem("Required", "нужен токен", "token"),
                new AccountProblem("Required", "нужен счёт", "brokerAccount")
            }));
        Assert.That(TInvestAccountRules.CheckFields(new string('а', 61), "t", "1").Single().Code, Is.EqualTo("InvalidName"));
    }

    // Second round of the review, finding 7: a token goes into the header of a call, so only printable ASCII without spaces
    // is taken; the ends are trimmed as before.
    [TestCase("t.abc def")]
    [TestCase("t.abc\ndef")]
    [TestCase("t.abc\r\ndef")]
    [TestCase("t.abc\tdef")]
    [TestCase("t.abc\u0000def")]
    [TestCase("t.abc\u007fdef")]
    [TestCase("t.токен")]
    [TestCase("t.abc\u00a0def")]
    [TestCase("t.abc\u200bdef")]
    public void A_token_with_a_space_a_control_or_a_letter_beyond_ASCII_is_refused_at_the_token(string token)
    {
        Assert.That(TInvestAccountRules.CheckToken(token), Is.EqualTo(new AccountProblem("InvalidToken", "токен — латинские буквы, цифры и знаки, без пробелов и переводов строки", "token")));
        Assert.That(TInvestAccountRules.CheckFields("Акции", token, "2000123456"), Is.EqualTo(new[] { new AccountProblem("InvalidToken", "токен — латинские буквы, цифры и знаки, без пробелов и переводов строки", "token") }));
    }

    [TestCase("t.Abc-123_xyz.~!")]
    [TestCase(" t.abc\n")]
    public void A_token_of_printable_ASCII_is_taken_with_its_ends_trimmed(string token)
    {
        Assert.That(TInvestAccountRules.CheckToken(token), Is.Null);
    }

    [Test]
    public void The_refusals_of_an_unseen_and_a_taken_account_name_the_account_and_its_name()
    {
        Assert.That(TInvestAccountRules.Unseen("2000999999"), Is.EqualTo(new AccountProblem("UnknownBrokerAccount", "токен не видит счёт 2000999999", "brokerAccount")));
        Assert.That(TInvestAccountRules.TakenAccount("Акции"), Is.EqualTo(new AccountProblem("TakenAccount", "этот счёт Т-Инвест уже добавлен под именем «Акции»", "brokerAccount")));
    }
}
