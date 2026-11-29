using Dapper;

using Npgsql;

using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Repositories;
using ProfitFox.Infrastructure.Security;
using ProfitFox.Tests.Integration.Presentation;

using AccountExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.Dapper.Repositories.Accounts;

/// <summary>
///     Change add-exchange-accounts, task 3.2 (design.md, decision 3): the accounts in <c>exchange_accounts</c> — spec
///     exchange-accounts «Секрет в базе», «Имя занято», «Второй ключ того же аккаунта», «Аккаунт удалён», «Тот же UID после
///     удаления»; change add-tinvest-accounts, task 2.4 — «Токен в базе», «Тот же счёт другим токеном», «Два счёта одного
///     токена», «Тот же счёт после удаления», «Имя занято аккаунтом другой биржи».
/// </summary>
[NonParallelizable]
public sealed class ExchangeAccountRepositoryTests
{
    private const string Secret = "s3cr3t-value";
    private const string Token = "t.token-value";
    private static readonly DateTimeOffset Added = new DateTimeOffset(2026, 11, 28, 10, 15, 0, TimeSpan.Zero);
    private readonly AesGcmSecretProtector _protector = new AesGcmSecretProtector(Convert.FromBase64String(BenchTestApplication.TestMasterKey));
    private IExchangeAccountRepository _accounts = null!;

    [SetUp]
    public async Task Empty()
    {
        await BenchDatabase.Reset();
        _accounts = BenchServices.Get<IExchangeAccountRepository>();
    }

    [Test]
    public async Task An_added_account_is_listed_found_and_gives_back_its_secret()
    {
        ExchangeAccount main = Account("Основной", 104857321);
        ExchangeAccount ideas = Account("Суб-счёт идей", 104850011, Added.AddMinutes(1));

        Assert.That(await Add(main), Is.True);
        Assert.That(await Add(ideas), Is.True);

        Assert.That(await _accounts.AllAsync(CancellationToken.None), Is.EqualTo(new[] { main, ideas }));
        Assert.That(await _accounts.FindAsync(main.Id, CancellationToken.None), Is.EqualTo(main));
        Assert.That(_protector.Reveal(main.Id, (await _accounts.SecretAsync(main.Id, CancellationToken.None))!), Is.EqualTo(Secret));
        Assert.That(await _accounts.FindAsync(Guid.NewGuid(), CancellationToken.None), Is.Null);
        Assert.That(await _accounts.SecretAsync(Guid.NewGuid(), CancellationToken.None), Is.Null);
    }

    // Spec «Секрет в базе».
    [Test]
    public async Task No_column_of_the_database_has_the_secret()
    {
        await Add(Account("Основной", 104857321));

        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        string row = await connection.ExecuteScalarAsync<string>("SELECT row_to_json(a)::text || encode(secret_ciphertext, 'escape') || encode(secret_nonce, 'escape') || encode(secret_tag, 'escape') FROM exchange_accounts a") ?? "";
        Assert.That(row, Does.Contain("Основной"));
        Assert.That(row, Does.Not.Contain(Secret));
    }

    // Spec «Имя занято»: without regard to case.
    [Test]
    public async Task A_name_another_account_has_in_any_case_is_refused()
    {
        await Add(Account("Основной", 104857321));

        Assert.That(await Add(Account("основной", 104850011)), Is.False);
        Assert.That(await _accounts.AllAsync(CancellationToken.None), Has.Count.EqualTo(1));
    }

    // Spec «Второй ключ того же аккаунта».
    [Test]
    public async Task A_second_account_of_one_uid_is_refused()
    {
        await Add(Account("Основной", 104857321));

        Assert.That(await Add(Account("Второй ключ", 104857321)), Is.False);
        Assert.That(await _accounts.AllAsync(CancellationToken.None), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task A_rename_keeps_the_key_and_the_uid_and_a_taken_name_is_refused()
    {
        ExchangeAccount old = Account("Старый", 104857321);
        ExchangeAccount other = Account("Основной", 104850011);
        await Add(old);
        await Add(other);

        Assert.That(await _accounts.RenameAsync(old.Id, "Запасной", CancellationToken.None), Is.True);
        Assert.That(await _accounts.RenameAsync(old.Id, "ОСНОВНОЙ", CancellationToken.None), Is.False);
        Assert.That(await _accounts.RenameAsync(old.Id, "запасной", CancellationToken.None), Is.True, "its own name in another case");

        Assert.That(await _accounts.FindAsync(old.Id, CancellationToken.None), Is.EqualTo(old with { Name = "запасной" }));
    }

    // Spec «Аккаунт удалён», «Тот же UID после удаления».
    [Test]
    public async Task A_deleted_account_goes_with_its_secret_and_its_uid_may_be_added_again()
    {
        ExchangeAccount old = Account("Старый", 104850011);
        await Add(old);

        Assert.That(await _accounts.DeleteAsync(old.Id, CancellationToken.None), Is.True);
        Assert.That(await _accounts.DeleteAsync(old.Id, CancellationToken.None), Is.False);

        Assert.That(await _accounts.AllAsync(CancellationToken.None), Is.Empty);
        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        Assert.That(await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM exchange_accounts"), Is.Zero);
        Assert.That(await Add(Account("Старый", 104850011)), Is.True);
    }

    // Change add-exchange-accounts, task 3.3 (design.md, decision 11): the margin mode is kept with the account, replaced by
    // the one read later, and may be none.
    [Test]
    public async Task The_margin_mode_is_kept_replaced_and_may_be_none()
    {
        ExchangeAccount main = Account("Основной", 104857321) with { MarginMode = "ISOLATED_MARGIN" };
        ExchangeAccount old = Account("Старый", 104850011);
        await Add(main);
        await Add(old);

        Assert.That((await _accounts.FindAsync(main.Id, CancellationToken.None))!.MarginMode, Is.EqualTo("ISOLATED_MARGIN"));
        Assert.That((await _accounts.FindAsync(old.Id, CancellationToken.None))!.MarginMode, Is.Null);

        Assert.That(await _accounts.SetMarginModeAsync(main.Id, "REGULAR_MARGIN", CancellationToken.None), Is.True);
        Assert.That(await _accounts.SetMarginModeAsync(old.Id, "FUTURE_MARGIN", CancellationToken.None), Is.True);
        Assert.That(await _accounts.SetMarginModeAsync(Guid.NewGuid(), "REGULAR_MARGIN", CancellationToken.None), Is.False);

        Assert.That(
            (await _accounts.AllAsync(CancellationToken.None)).Select(account => (account.Name, account.MarginMode)),
            Is.EquivalentTo(new[] { ("Основной", (string?)"REGULAR_MARGIN"), ("Старый", "FUTURE_MARGIN") }));
        Assert.That(await _accounts.SetMarginModeAsync(main.Id, null, CancellationToken.None), Is.True);
        Assert.That((await _accounts.FindAsync(main.Id, CancellationToken.None))!.MarginMode, Is.Null);
    }

    // Change add-tinvest-accounts, task 2.4 (design.md, decision 1): an account of T-Invest is kept with its exchange, its
    // account at the broker, the name of that account, its margin trading and the tariff, and its token as the secret.
    [Test]
    public async Task An_account_of_TInvest_is_kept_with_its_account_at_the_broker_and_its_token()
    {
        ExchangeAccount main = Account("Основной", 104857321);
        ExchangeAccount stocks = Broker("Акции", "2000123456", Added.AddMinutes(1)) with { MarginMode = ExchangeAccount.MarginEnabled, Tariff = "investor" };
        await Add(main);

        Assert.That(await _accounts.AddAsync(stocks, _protector.Protect(stocks.Id, Token), CancellationToken.None), Is.True);

        Assert.That(await _accounts.AllAsync(CancellationToken.None), Is.EqualTo(new[] { main, stocks }));
        Assert.That(await _accounts.FindAsync(stocks.Id, CancellationToken.None), Is.EqualTo(stocks));
        Assert.That(_protector.Reveal(stocks.Id, (await _accounts.SecretAsync(stocks.Id, CancellationToken.None))!), Is.EqualTo(Token));
        Assert.That((await _accounts.FindAsync(main.Id, CancellationToken.None))!.Exchange, Is.EqualTo(AccountExchange.Bybit));
    }

    // Spec «Токен в базе».
    [Test]
    public async Task No_column_of_the_database_has_the_token()
    {
        ExchangeAccount stocks = Broker("Акции", "2000123456");
        await _accounts.AddAsync(stocks, _protector.Protect(stocks.Id, Token), CancellationToken.None);

        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        string row = await connection.ExecuteScalarAsync<string>("SELECT row_to_json(a)::text || encode(secret_ciphertext, 'escape') || encode(secret_nonce, 'escape') || encode(secret_tag, 'escape') FROM exchange_accounts a") ?? "";
        Assert.That(row, Does.Contain("2000123456"));
        Assert.That(row, Does.Not.Contain(Token));
    }

    // Spec «Тот же счёт другим токеном».
    [Test]
    public async Task A_second_account_of_one_account_at_the_broker_is_refused()
    {
        await AddBroker(Broker("Акции", "2000123456"));

        Assert.That(await AddBroker(Broker("Другой токен", "2000123456"), "t.other-token"), Is.False);
        Assert.That(await _accounts.AllAsync(CancellationToken.None), Has.Count.EqualTo(1));
    }

    // Spec «Два счёта одного токена».
    [Test]
    public async Task Two_accounts_at_the_broker_of_one_token_are_two_accounts()
    {
        Assert.That(await AddBroker(Broker("Акции", "2000123456")), Is.True);
        Assert.That(await AddBroker(Broker("Акции 2", "2000777777", Added.AddMinutes(1))), Is.True);

        Assert.That((await _accounts.AllAsync(CancellationToken.None)).Select(account => (account.Exchange, account.BrokerAccount)), Is.EqualTo(new[] { (AccountExchange.TInvest, (string?)"2000123456"), (AccountExchange.TInvest, "2000777777") }));
    }

    // Spec «Тот же счёт после удаления».
    [Test]
    public async Task An_account_at_the_broker_may_be_added_again_after_its_removal()
    {
        ExchangeAccount old = Broker("Акции", "2000123456");
        await AddBroker(old);

        Assert.That(await _accounts.DeleteAsync(old.Id, CancellationToken.None), Is.True);

        Assert.That(await AddBroker(Broker("Акции", "2000123456"), "t.new-token"), Is.True);
    }

    // Spec «Имя занято аккаунтом другой биржи».
    [Test]
    public async Task A_name_an_account_of_another_exchange_has_is_refused()
    {
        await Add(Account("Основной", 104857321));

        Assert.That(await AddBroker(Broker("основной", "2000123456")), Is.False);
        Assert.That(await _accounts.RenameAsync((await AllOf(AccountExchange.Bybit)).Single().Id, "ОСНОВНОЙ", CancellationToken.None), Is.True, "its own name");
    }

    [Test]
    public async Task The_margin_trading_and_the_tariff_are_kept_and_replaced()
    {
        ExchangeAccount stocks = Broker("Акции", "2000123456") with { MarginMode = ExchangeAccount.MarginDisabled, Tariff = "investor" };
        await AddBroker(stocks);

        Assert.That(await _accounts.SetMarginModeAsync(stocks.Id, ExchangeAccount.MarginEnabled, CancellationToken.None), Is.True);
        Assert.That(await _accounts.SetTariffAsync(stocks.Id, "trader", CancellationToken.None), Is.True);
        Assert.That(await _accounts.SetTariffAsync(Guid.NewGuid(), "trader", CancellationToken.None), Is.False);

        ExchangeAccount kept = (await _accounts.FindAsync(stocks.Id, CancellationToken.None))!;
        Assert.That((kept.MarginMode, kept.Tariff), Is.EqualTo(((string?)ExchangeAccount.MarginEnabled, (string?)"trader")));
        Assert.That(await _accounts.SetTariffAsync(stocks.Id, null, CancellationToken.None), Is.True);
        Assert.That((await _accounts.FindAsync(stocks.Id, CancellationToken.None))!.Tariff, Is.Null);
    }

    private async Task<IReadOnlyList<ExchangeAccount>> AllOf(AccountExchange exchange)
    {
        return [.. (await _accounts.AllAsync(CancellationToken.None)).Where(account => account.Exchange == exchange)];
    }

    private Task<bool> AddBroker(ExchangeAccount account, string token = Token)
    {
        return _accounts.AddAsync(account, _protector.Protect(account.Id, token), CancellationToken.None);
    }

    private static ExchangeAccount Broker(string name, string brokerAccount, DateTimeOffset? added = null)
    {
        return new ExchangeAccount(Guid.NewGuid(), name, null, null, added ?? Added, Exchange: AccountExchange.TInvest, BrokerAccount: brokerAccount, BrokerAccountName: "Брокерский счёт");
    }

    private Task<bool> Add(ExchangeAccount account)
    {
        return _accounts.AddAsync(account, _protector.Protect(account.Id, Secret), CancellationToken.None);
    }

    private static ExchangeAccount Account(string name, long uid, DateTimeOffset? added = null)
    {
        return new ExchangeAccount(Guid.NewGuid(), name, uid, $"key-{uid}", added ?? Added);
    }
}
