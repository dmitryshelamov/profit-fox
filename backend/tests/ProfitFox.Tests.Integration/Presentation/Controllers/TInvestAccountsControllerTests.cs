using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

using Dapper;

using Grpc.Core;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Hosting;

using Npgsql;

using ProfitFox.Presentation;
using ProfitFox.Presentation.Contracts.Accounts;
using ProfitFox.Presentation.Contracts.Errors;
using ProfitFox.Tests.Integration.Exchange;
using ProfitFox.Tests.Integration.MarketData;
using ProfitFox.Tests.Shared.Fakes.Exchange;
using ProfitFox.Tests.Shared.Logging;

using Tinkoff.InvestApi.V1;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change add-tinvest-accounts, tasks 4.1–4.4 (design.md, decision 3): <c>/api/accounts/tinvest</c> over the test database
///     with the fake T-Invest of this machine — the accounts of a token, the addition, the balance, the list, a new name and
///     the removal; spec exchange-accounts «Токена в ответе нет», «Токен в базе», «Токен в журнале», «Т-Инвест молчит».
/// </summary>
[NonParallelizable]
public sealed class TInvestAccountsControllerTests
{
    private const string Token = "t.token-value-of-the-test";
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    private MarketDataServer _market = null!;
    private FakeTInvest _broker = null!;
    private FakeKeyInspector _bybit = null!;
    private ListLogger _log = null!;
    private BenchTestApplication _api = null!;

    [SetUp]
    public async Task Start()
    {
        await BenchDatabase.Reset();
        _market = await MarketDataServer.Start();
        _broker = await FakeTInvest.Start();
        _bybit = new FakeKeyInspector();
        _log = new ListLogger();
        _api = new BenchTestApplication(
            _market,
            exchange: _bybit,
            tinvest: _broker,
            settings: new Dictionary<string, string?> { ["TInvest:CallTimeout"] = "00:00:01" },
            log: _log);
    }

    [TearDown]
    public async Task Stop()
    {
        await _api.DisposeAsync();
        await _broker.DisposeAsync();
        await _market.DisposeAsync();
        // Spec «Токен в журнале»: no record of the API, of any category, has the token or the text of the broker.
        Assert.That(_log.Entries.Select(entry => entry.Message), Has.None.Contains(Token).And.None.Contains(FakeTInvest.BrokerText));
    }

    // Spec «Два счёта», «Токен только для чтения», «Токена в ответе нет».
    [Test]
    public async Task The_accounts_of_a_token_are_answered_with_whether_each_is_suitable_and_without_the_token()
    {
        _broker.Accounts(
            FakeTInvest.Broker("2000123456", "Брокерский счёт"),
            FakeTInvest.Broker("2000654321", "ИИС", AccountType.TinkoffIis),
            FakeTInvest.Broker("2000777777", "Только чтение", access: AccessLevel.AccountAccessLevelReadOnly));

        HttpResponseMessage answer = await Brokers(Token);

        string body = await answer.Content.ReadAsStringAsync();
        Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        TInvestBrokerAccountResponse[] accounts = JsonSerializer.Deserialize<TInvestBrokerAccountResponse[]>(body, Json)!;
        Assert.That(accounts, Is.EqualTo(new[]
        {
            new TInvestBrokerAccountResponse("2000123456", "Брокерский счёт", "broker", "open", "full", true, null),
            new TInvestBrokerAccountResponse("2000654321", "ИИС", "iis", "open", "full", false, "нужен брокерский счёт, это ИИС"),
            new TInvestBrokerAccountResponse("2000777777", "Только чтение", "broker", "open", "readOnly", false, "токен не может торговать: нужен полный доступ")
        }));
        Assert.That(body, Does.Not.Contain(Token).And.Not.Contain("t.token"));
        Assert.That(_broker.Calls.Single().Headers["authorization"], Is.EqualTo($"Bearer {Token}"));
        Assert.That(await Count("SELECT count(*) FROM exchange_accounts"), Is.Zero, "nothing is kept");
    }

    // Spec «Токен не принят», «Доступ запрещён».
    [TestCase(StatusCode.Unauthenticated)]
    [TestCase(StatusCode.PermissionDenied)]
    public async Task A_token_T_Invest_rejects_is_refused_at_the_token(StatusCode status)
    {
        _broker.Refuse("GetAccounts", status, "40003");

        HttpResponseMessage answer = await Brokers(Token);

        RequestError error = (await Errors(answer)).Single();
        Assert.That((error.Code, error.Field, error.Reason), Is.EqualTo(("TokenRejected", (string?)"token", "Т-Инвест не принимает токен (код 40003)")));
        Assert.That(_log.Entries.Select(entry => entry.Message), Has.Some.Contains($"T-Invest refused GetAccounts: {status}"), "the refusal is in the journal");
    }

    // Third round of the review, finding 1 (spec «Отказ без числа брокера»): a refusal of the token whose detail is a text,
    // not the number of the broker, is still a refusal at the token — not «Т-Инвест не отвечает» for ever.
    [Test]
    public async Task A_token_T_Invest_rejects_with_a_text_in_place_of_the_number_is_refused_at_the_token_too()
    {
        _broker.Refuse("GetAccounts", StatusCode.Unauthenticated, "Authentication token is missing or invalid");

        HttpResponseMessage answer = await Brokers(Token);

        RequestError error = (await Errors(answer)).Single();
        Assert.That((error.Code, error.Field, error.Reason), Is.EqualTo(("TokenRejected", (string?)"token", "Т-Инвест не принимает токен (код —)")));
        Assert.That(_log.Entries.Select(entry => entry.Message), Has.Some.Contains("T-Invest refused GetAccounts: Unauthenticated, code —").And.None.Contains("Authentication token is missing"));
    }

    // Second round of the review, finding 3: a page of a proxy with 401 is not «Т-Инвест не принимает токен» at the token.
    [Test]
    public async Task A_page_of_HTML_with_401_is_an_unavailable_broker_not_a_refusal_at_the_token()
    {
        _broker.Html("GetAccounts", 401);

        HttpResponseMessage answer = await Brokers(Token);

        Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable), await answer.Content.ReadAsStringAsync());
        Assert.That(await Detail(answer), Is.EqualTo("Т-Инвест не отвечает: попробуйте ещё раз позже."));
    }

    // Spec «Т-Инвест недоступен», «Т-Инвест молчит».
    [Test]
    public async Task A_broker_that_does_not_answer_or_keeps_silent_is_unavailable_and_the_request_does_not_hang()
    {
        _broker.Refuse("GetAccounts", StatusCode.Unavailable, "");
        HttpResponseMessage down = await Brokers(Token);
        Assert.That(down.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(await Detail(down), Is.EqualTo("Т-Инвест не отвечает: попробуйте ещё раз позже."));

        _broker.Accounts(FakeTInvest.Broker("2000123456", "Брокерский счёт")).Silent("GetAccounts", TimeSpan.FromSeconds(30));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        HttpResponseMessage silent = await Brokers(Token);
        Assert.That(silent.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
    }

    // Second round of the review, finding 2: a certificate the bench does not trust is told as such, with the root file, not
    // as a broker that does not answer.
    [Test]
    public async Task A_certificate_the_bench_does_not_trust_is_told_with_the_root_file()
    {
        await using FakeTInvest untrusted = await FakeTInvest.Start(TestCertificates.Instance.SelfSigned);
        var log = new ListLogger();
        await using var api = new BenchTestApplication(_market, tinvest: untrusted, log: log);

        HttpResponseMessage answer = await api.Http.PostAsJsonAsync("/api/accounts/tinvest/brokers", new TInvestBrokersRequest(Token), Json);

        Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway), await answer.Content.ReadAsStringAsync());
        Assert.That(await Detail(answer), Is.EqualTo("Стенд не доверяет сертификату Т-Инвест: положите корневой сертификат russian_trusted_root_ca.cer в Clients/TInvest/Certificates рядом с приложением."));
        Assert.That(log.Entries.Select(entry => entry.Message), Has.Some.Contains("T-Invest is not trusted for GetAccounts"));
        Assert.That(log.Entries.Select(entry => entry.Message), Has.None.Contains(Token));
        Assert.That(untrusted.Calls, Is.Empty);
    }

    // Fourth round, item 2: a certificate the root file cannot cure — another name, a date past its end — is told as what it
    // is, without the advice about the root file; the journal names the full reason, never the token.
    [TestCase("other-name", "Стенд не доверяет сертификату Т-Инвест: имя в сертификате сервера не совпадает с адресом TInvest:Endpoint. Корневой сертификат тут не поможет.", "RemoteCertificateNameMismatch")]
    [TestCase("expired", "Стенд не доверяет сертификату Т-Инвест: сертификат сервера или его цепочки просрочен или ещё не действует. Проверьте часы этой машины; корневой сертификат тут не поможет.", "NotTimeValid")]
    public async Task A_certificate_the_root_file_cannot_cure_is_told_without_the_advice_about_the_root_file(string kind, string detail, string reason)
    {
        TestCertificates certificates = TestCertificates.Instance;
        await using FakeTInvest untrusted = await FakeTInvest.Start(kind == "expired" ? certificates.Expired : certificates.OtherName, [certificates.Intermediate]);
        var log = new ListLogger();
        await using var api = new BenchTestApplication(_market, tinvest: untrusted, log: log);

        HttpResponseMessage answer = await api.Http.PostAsJsonAsync("/api/accounts/tinvest/brokers", new TInvestBrokersRequest(Token), Json);

        Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway), await answer.Content.ReadAsStringAsync());
        Assert.That(await Detail(answer), Is.EqualTo(detail));
        Assert.That(await Detail(answer), Does.Not.Contain("russian_trusted_root_ca.cer"));
        string record = log.Entries.Select(entry => entry.Message).Single(message => message.Contains("T-Invest is not trusted for GetAccounts", StringComparison.Ordinal));
        Assert.That(record, Does.Contain(reason), "the full reason is in the journal");
        Assert.That(log.Entries.Select(entry => entry.Message), Has.None.Contains(Token));
        Assert.That(untrusted.Calls, Is.Empty);
    }

    // Second round of the review, finding 7: a token with a space, a line break or a letter beyond ASCII is 422 at the token
    // for both «Найти счета» and «Сохранить», before any call, and is in no record of the journal.
    [TestCase("t.token value-of-the-test")]
    [TestCase("t.token\nvalue-of-the-test")]
    [TestCase("t.токен-value-of-the-test")]
    public async Task A_token_of_another_format_is_refused_at_the_token_without_a_call_of_T_Invest(string token)
    {
        RequestError found = (await Errors(await Brokers(token))).Single();
        RequestError saved = (await Errors(await AddTInvest("Акции", token, "2000123456"))).Single();

        Assert.That((found.Code, found.Field), Is.EqualTo(("InvalidToken", (string?)"token")));
        Assert.That((saved.Code, saved.Field), Is.EqualTo(("InvalidToken", (string?)"token")));
        Assert.That(_broker.Calls, Is.Empty);
        Assert.That(await Count("SELECT count(*) FROM exchange_accounts"), Is.Zero);
        Assert.That(_log.Entries.Select(entry => entry.Message), Has.None.Contains("value-of-the-test"));
    }

    [Test]
    public async Task No_token_is_refused_at_the_token_without_a_call_of_T_Invest()
    {
        Assert.That((await Errors(await Brokers(" "))).Single().Field, Is.EqualTo("token"));
        Assert.That((await Errors(await AddTInvest("Акции", "", "2000123456"))).Select(error => error.Field), Is.EqualTo(new[] { "token" }));
        Assert.That(_broker.Calls, Is.Empty);
    }

    // Spec «Аккаунт добавлен», «Аккаунт Т-Инвест в списке», «Прежние аккаунты», «Токена в ответе нет», «Токен в базе».
    [Test]
    public async Task An_added_account_of_T_Invest_is_listed_with_its_account_at_the_broker_next_to_an_account_of_Bybit()
    {
        _bybit.Key("key-main", FakeKeyInspector.Trading(104857321)).Mode("key-main", "REGULAR_MARGIN");
        _broker.Answer("GetInfo", new GetInfoResponse { Tariff = "trader" });
        Assert.That((await _api.Http.PostAsJsonAsync("/api/accounts", new AddAccountRequest("Основной", "key-main", "s3cr3t-value"), Json)).StatusCode, Is.EqualTo(HttpStatusCode.Created));

        HttpResponseMessage added = await AddTInvest("Акции", Token, "2000123456");
        HttpResponseMessage list = await _api.Http.GetAsync("/api/accounts");

        string addedBody = await added.Content.ReadAsStringAsync();
        string listBody = await list.Content.ReadAsStringAsync();
        Assert.That(added.StatusCode, Is.EqualTo(HttpStatusCode.Created), addedBody);
        AccountResponse[] accounts = JsonSerializer.Deserialize<AccountResponse[]>(listBody, Json)!;
        Assert.That(accounts.Select(account => (account.Name, account.Exchange, account.Uid, account.ApiKey, account.BrokerAccount, account.BrokerAccountName, account.MarginMode, account.Tariff)), Is.EqualTo(new[]
        {
            ("Основной", "bybit", (long?)104857321, (string?)"key-main", (string?)null, (string?)null, (string?)"REGULAR_MARGIN", (string?)null),
            ("Акции", "tinvest", null, null, "2000123456", "Брокерский счёт", "MARGIN_ENABLED", "trader")
        }));
        JsonObject stocks = JsonNode.Parse(listBody)!.AsArray()[1]!.AsObject();
        Assert.That(stocks.Select(property => property.Key), Has.None.EqualTo("uid").And.None.EqualTo("apiKey"), "no UID and no key in the answer");
        Assert.That(addedBody + listBody, Does.Not.Contain(Token));
        Assert.That(
            await Scalar("SELECT string_agg(row_to_json(a)::text || encode(secret_ciphertext, 'escape') || encode(secret_nonce, 'escape') || encode(secret_tag, 'escape'), '') FROM exchange_accounts a"),
            Does.Contain("2000123456").And.Not.Contain(Token));
    }

    // Spec «Тот же счёт другим токеном», «Имя занято аккаунтом другой биржи», «Доступ забрали между шагами».
    [Test]
    public async Task A_taken_account_a_taken_name_and_a_token_that_only_reads_now_are_refused_at_their_fields()
    {
        await AddTInvest("Акции", Token, "2000123456");

        Assert.That((await Errors(await AddTInvest("Другой", "t.other-token", "2000123456"))).Single().Code, Is.EqualTo("TakenAccount"));
        _broker.Accounts(FakeTInvest.Broker("2000123456", "Брокерский счёт"), FakeTInvest.Broker("2000777777", "Второй"));
        Assert.That((await Errors(await AddTInvest("акции", Token, "2000777777"))).Single().Field, Is.EqualTo("name"));
        _broker.Accounts(FakeTInvest.Broker("2000777777", "Второй", access: AccessLevel.AccountAccessLevelReadOnly));
        Assert.That((await Errors(await AddTInvest("Акции 2", Token, "2000777777"))).Single().Field, Is.EqualTo("token"));
        Assert.That(await Count("SELECT count(*) FROM exchange_accounts"), Is.EqualTo(1));
    }

    // Spec «Т-Инвест не ответил при добавлении».
    [Test]
    public async Task A_margin_trading_T_Invest_did_not_tell_in_time_saves_nothing()
    {
        _broker.Refuse("GetMarginAttributes", StatusCode.DeadlineExceeded, "");

        HttpResponseMessage answer = await AddTInvest("Акции", Token, "2000123456");

        Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(await Count("SELECT count(*) FROM exchange_accounts"), Is.Zero);
    }

    // Spec «Рубли показаны», «Тариф рядом», «Включили у брокера», «Идёт пересчёт лимитов», «Токен отозван».
    [Test]
    public async Task The_balance_of_an_account_of_T_Invest_is_in_roubles_with_the_tariff_and_the_margin_trading_now()
    {
        _broker.Refuse("GetMarginAttributes", StatusCode.InvalidArgument, "30051");
        AccountResponse account = (await (await AddTInvest("Акции", Token, "2000123456")).Content.ReadFromJsonAsync<AccountResponse>(Json))!;
        Assert.That(account.MarginMode, Is.EqualTo("MARGIN_DISABLED"));
        _broker.Positions(151000.50m, 1000.00m).Answer("GetMarginAttributes", new GetMarginAttributesResponse()).Answer("GetInfo", new GetInfoResponse { Tariff = "trader" });

        HttpResponseMessage shown = await _api.Http.GetAsync($"/api/accounts/{account.Id}/balance");

        string body = await shown.Content.ReadAsStringAsync();
        Assert.That(shown.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(JsonSerializer.Deserialize<AccountBalanceResponse>(body, Json), Is.EqualTo(new AccountBalanceResponse(150000.50m, "MARGIN_ENABLED", "RUB", "trader", true)));
        Assert.That((await List()).Single().MarginMode, Is.EqualTo("MARGIN_ENABLED"), "the margin trading is kept");
        Assert.That(await Scalar("SELECT row_to_json(a)::text FROM exchange_accounts a"), Does.Not.Contain("150000"), "the balance is not kept");

        _broker.Positions(151000.50m, limitsLoading: true);
        HttpResponseMessage recounting = await _api.Http.GetAsync($"/api/accounts/{account.Id}/balance");
        Assert.That(recounting.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(await Detail(recounting), Does.Contain("пересчитывает лимиты").And.Not.Contain("151000"));

        _broker.Refuse("GetAccounts", StatusCode.Unauthenticated, "40003");
        HttpResponseMessage revoked = await _api.Http.GetAsync($"/api/accounts/{account.Id}/balance");
        Assert.That((await Errors(revoked)).Single().Field, Is.EqualTo("token"));
        Assert.That(await List(), Has.Length.EqualTo(1), "the account stays");
    }

    // Spec «Счёт пропал у токена» (second round of the review, finding 4): the balance answers at once, without asking the
    // broker about an account the token does not see; and it says (third round, finding 4) that the balance was not read
    // and why, so that its nought is not shown as a balance.
    [Test]
    public async Task The_balance_of_an_account_the_token_no_longer_sees_is_answered_at_once_as_not_read_and_not_tradable()
    {
        AccountResponse account = (await (await AddTInvest("Акции", Token, "2000123456")).Content.ReadFromJsonAsync<AccountResponse>(Json))!;
        _broker.Accounts(FakeTInvest.Broker("2000777777", "Другой счёт"));
        int calls = _broker.Calls.Count;

        HttpResponseMessage shown = await _api.Http.GetAsync($"/api/accounts/{account.Id}/balance");

        string body = await shown.Content.ReadAsStringAsync();
        Assert.That(shown.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
        Assert.That(JsonSerializer.Deserialize<AccountBalanceResponse>(body, Json), Is.EqualTo(new AccountBalanceResponse(0m, account.MarginMode, "RUB", account.Tariff, false, false, "Токен больше не видит счёт 2000123456")));
        using (var json = JsonDocument.Parse(body))
        {
            Assert.That(json.RootElement.GetProperty("read").GetBoolean(), Is.False);
            Assert.That(json.RootElement.GetProperty("notRead").GetString(), Is.EqualTo("Токен больше не видит счёт 2000123456"));
            Assert.That(json.RootElement.GetProperty("free").GetDecimal(), Is.Zero, "free stays a number, as the contract of Bybit has it");
        }

        Assert.That(_broker.Calls.Skip(calls).Select(call => call.Method), Is.EqualTo(new[] { "GetAccounts" }));
    }

    // Third round of the review, finding 4: a balance that was read says so — of T-Invest and of Bybit —, and names no reason.
    [Test]
    public async Task A_balance_that_was_read_says_so_and_names_no_reason()
    {
        AccountResponse stocks = (await (await AddTInvest("Акции", Token, "2000123456")).Content.ReadFromJsonAsync<AccountResponse>(Json))!;
        _broker.Positions(10m);
        _bybit.Free("key-main", 1250.40m);
        AccountResponse main = (await (await _api.Http.PostAsJsonAsync("/api/accounts", new AddAccountRequest("Основной", "key-main", "s3cr3t-value"), Json)).Content.ReadFromJsonAsync<AccountResponse>(Json))!;

        foreach (AccountResponse account in new[] { stocks, main })
        {
            using var json = JsonDocument.Parse(await _api.Http.GetStringAsync($"/api/accounts/{account.Id}/balance"));
            Assert.That(json.RootElement.GetProperty("read").GetBoolean(), Is.True, account.Name);
            Assert.That(json.RootElement.TryGetProperty("notRead", out _), Is.False, account.Name);
        }
    }

    // Spec «Переименование биржу не меняет»; the removal of an account of T-Invest.
    [Test]
    public async Task A_new_name_keeps_the_exchange_and_the_account_and_the_removal_takes_the_token_away()
    {
        AccountResponse account = (await (await AddTInvest("Акции", Token, "2000123456")).Content.ReadFromJsonAsync<AccountResponse>(Json))!;
        int calls = _broker.Calls.Count;

        HttpResponseMessage renamed = await _api.Http.PutAsJsonAsync($"/api/accounts/{account.Id}", new RenameAccountRequest("Брокерский"), Json);

        AccountResponse after = (await renamed.Content.ReadFromJsonAsync<AccountResponse>(Json))!;
        Assert.That((after.Name, after.Exchange, after.BrokerAccount), Is.EqualTo(("Брокерский", "tinvest", (string?)"2000123456")));
        Assert.That((await List()).Single().Exchange, Is.EqualTo("tinvest"));
        Assert.That(_broker.Calls, Has.Count.EqualTo(calls), "neither the list nor a new name calls T-Invest");

        Assert.That((await _api.Http.DeleteAsync($"/api/accounts/{account.Id}")).StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That(await Count("SELECT count(*) FROM exchange_accounts"), Is.Zero);
    }

    // Change add-tinvest-accounts, task 5.1: spec «В диалоге только свои» — the list of the dialog of an entry is that of Bybit.
    [Test]
    public async Task The_list_of_one_exchange_has_only_its_accounts()
    {
        _bybit.Key("key-main", FakeKeyInspector.Trading(104857321));
        await _api.Http.PostAsJsonAsync("/api/accounts", new AddAccountRequest("Основной", "key-main", "s3cr3t-value"), Json);
        await AddTInvest("Акции", Token, "2000123456");

        AccountResponse[] bybit = (await _api.Http.GetFromJsonAsync<AccountResponse[]>("/api/accounts?exchange=bybit", Json))!;
        AccountResponse[] tinvest = (await _api.Http.GetFromJsonAsync<AccountResponse[]>("/api/accounts?exchange=tinvest", Json))!;

        Assert.That(bybit.Select(account => account.Name), Is.EqualTo(new[] { "Основной" }));
        Assert.That(tinvest.Select(account => account.Name), Is.EqualTo(new[] { "Акции" }));
        Assert.That((await List()).Select(account => account.Name), Is.EqualTo(new[] { "Основной", "Акции" }), "without the parameter the list is whole");
        Assert.That((await Errors(await _api.Http.GetAsync("/api/accounts?exchange=binance"))).Single().Field, Is.EqualTo("exchange"));
    }

    // Spec «Токена в ответе нет»: only the requests have a field of the token, and the address of the accounts of a token is a POST.
    [Test]
    public async Task The_OpenAPI_document_has_the_token_only_in_the_requests()
    {
        await using WebApplicationFactory<Program> development = _api.WithWebHostBuilder(builder => builder.UseEnvironment(Environments.Development));
        using HttpClient http = development.CreateClient();

        JsonNode document = JsonNode.Parse(await http.GetStringAsync("/openapi/v1.json"))!;

        JsonObject schemas = document["components"]!["schemas"]!.AsObject();
        string[] withToken = [.. schemas.Where(schema => schema.Value!["properties"] is JsonObject properties && properties.Any(property => property.Key.Contains("token", StringComparison.OrdinalIgnoreCase))).Select(schema => schema.Key)];
        Assert.That(withToken, Is.EquivalentTo(new[] { "AddTInvestAccountRequest", "TInvestBrokersRequest" }));
        Assert.That(document["paths"]!["/api/accounts/tinvest/brokers"]!.AsObject().Select(method => method.Key), Is.EqualTo(new[] { "post" }));
        Assert.That(document["paths"]!["/api/accounts/tinvest"]!.AsObject().Select(method => method.Key), Is.EqualTo(new[] { "post" }));
    }

    private Task<HttpResponseMessage> Brokers(string token)
    {
        return _api.Http.PostAsJsonAsync("/api/accounts/tinvest/brokers", new TInvestBrokersRequest(token), Json);
    }

    private Task<HttpResponseMessage> AddTInvest(string name, string token, string brokerAccount)
    {
        return _api.Http.PostAsJsonAsync("/api/accounts/tinvest", new AddTInvestAccountRequest(name, token, brokerAccount), Json);
    }

    private async Task<AccountResponse[]> List()
    {
        return (await _api.Http.GetFromJsonAsync<AccountResponse[]>("/api/accounts", Json))!;
    }

    private static async Task<RequestError[]> Errors(HttpResponseMessage response)
    {
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity), await response.Content.ReadAsStringAsync());
        return [.. (await response.Content.ReadFromJsonAsync<ErrorResponse>(Json))!.Errors];
    }

    private static async Task<string> Detail(HttpResponseMessage response)
    {
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["detail"]!.GetValue<string>();
    }

    private static async Task<long> Count(string sql)
    {
        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<long>(sql);
    }

    private static async Task<string> Scalar(string sql)
    {
        await using NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync();
        return await connection.ExecuteScalarAsync<string>(sql) ?? "";
    }
}
