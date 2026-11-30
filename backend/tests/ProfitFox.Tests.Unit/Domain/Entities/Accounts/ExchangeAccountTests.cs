using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Tests.Unit.Domain.Entities.Accounts;

/// <summary>
///     Change add-tinvest-accounts, task 2.1 (design.md, decision 1): spec exchange-accounts «Прежние аккаунты» — an account
///     made as before is of Bybit with its UID and key; an account of T-Invest has the account at the broker and neither a
///     UID nor a key, and its key is never taken for a call of Bybit.
/// </summary>
public sealed class ExchangeAccountTests
{
    private static readonly DateTimeOffset Added = new DateTimeOffset(2026, 11, 29, 10, 15, 0, TimeSpan.Zero);

    [Test]
    public void An_account_made_as_before_is_of_Bybit_with_its_uid_and_key()
    {
        var main = new ExchangeAccount(Guid.NewGuid(), "Основной", 104857321, "key-main", Added, "REGULAR_MARGIN");

        Assert.That(main.Exchange, Is.EqualTo(Exchange.Bybit));
        Assert.That((main.Uid, main.ApiKey, main.BybitKey, main.MarginMode), Is.EqualTo(((long?)104857321, (string?)"key-main", "key-main", (string?)"REGULAR_MARGIN")));
        Assert.That((main.BrokerAccount, main.BrokerAccountName, main.Tariff), Is.EqualTo(((string?)null, (string?)null, (string?)null)));
    }

    [Test]
    public void An_account_of_TInvest_has_the_account_at_the_broker_and_no_key_of_Bybit()
    {
        var stocks = new ExchangeAccount(
            Guid.NewGuid(),
            "Акции",
            null,
            null,
            Added,
            ExchangeAccount.MarginEnabled,
            Exchange: Exchange.TInvest,
            BrokerAccount: "2000123456",
            BrokerAccountName: "Брокерский счёт",
            Tariff: "trader");

        Assert.That((stocks.Exchange, stocks.BrokerAccount, stocks.BrokerAccountName, stocks.Tariff), Is.EqualTo((Exchange.TInvest, (string?)"2000123456", (string?)"Брокерский счёт", (string?)"trader")));
        Assert.That((stocks.Uid, stocks.ApiKey), Is.EqualTo(((long?)null, (string?)null)));
        Assert.That(() => stocks.BybitKey, Throws.InvalidOperationException.With.Message.Contains(stocks.Id.ToString()));
    }

    // Spec «Переименование биржу не меняет».
    [Test]
    public void A_new_name_keeps_the_exchange_and_the_account_at_the_broker()
    {
        var stocks = new ExchangeAccount(Guid.NewGuid(), "Акции", null, null, Added, Exchange: Exchange.TInvest, BrokerAccount: "2000123456");

        ExchangeAccount renamed = stocks with { Name = "Брокерский" };

        Assert.That((renamed.Exchange, renamed.BrokerAccount), Is.EqualTo((Exchange.TInvest, (string?)"2000123456")));
    }

    [Test]
    public void The_margin_trading_is_kept_by_two_words_of_its_own()
    {
        Assert.That((ExchangeAccount.MarginEnabled, ExchangeAccount.MarginDisabled), Is.EqualTo(("MARGIN_ENABLED", "MARGIN_DISABLED")));
    }
}
