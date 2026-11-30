using System.Diagnostics;

using Grpc.Core;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.ValueObjects.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts.Enums;
using ProfitFox.Infrastructure.Clients.TInvest;
using ProfitFox.Tests.Integration.Exchange;
using ProfitFox.Tests.Shared.Logging;

using Tinkoff.InvestApi.V1;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.TInvest;

/// <summary>
///     Change add-tinvest-accounts, task 3.4 (design.md, decision 5): the client of T-Invest over the fake one — the headers
///     <c>authorization</c> and <c>x-app-name</c>, the deadline of each call, the accounts and their access, the refusals by
///     their status, the margin trading, the free roubles and the tariff; spec exchange-accounts «Доступ запрещён», «Т-Инвест
///     молчит», «Токен в журнале». No call leaves this machine.
/// </summary>
[NonParallelizable]
public sealed class TInvestAccountClientTests
{
    private const string Token = "t.token-value-never-shown";
    private const string Account = "2000123456";

    private FakeTInvest _broker = null!;
    private ListLogger _log = null!;
    private TInvestChannel _channel = null!;
    private TInvestAccountClient _client = null!;

    [SetUp]
    public async Task Start()
    {
        _broker = await FakeTInvest.Start();
        _log = new ListLogger();
        var settings = new TInvestSettings { Endpoint = _broker.Endpoint, AppName = "profit-fox-test", CallTimeout = TimeSpan.FromMilliseconds(500) };
        _channel = TInvestChannel.Open(settings, new TInvestCertificates([TestCertificates.Instance.Root]));
        _client = new TInvestAccountClient(_channel, settings, new ListLogger<TInvestAccountClient>(_log));
    }

    [TearDown]
    public async Task Stop()
    {
        _channel.Dispose();
        await _broker.DisposeAsync();
        // Spec «Токен в журнале»: neither the token nor the text of the broker is in any record of any test.
        Assert.That(_log.Entries.Select(entry => entry.Message), Has.None.Contains(Token).And.None.Contains(FakeTInvest.BrokerText));
    }

    [Test]
    public async Task Every_call_carries_the_token_of_the_call_and_the_name_of_the_application()
    {
        await _client.AccountsAsync(Token, CancellationToken.None);
        await _client.MarginAsync(Token, Account, CancellationToken.None);
        await _client.FreeAsync(Token, Account, CancellationToken.None);
        await _client.TariffAsync("t.other-token", CancellationToken.None);

        Assert.That(_broker.Calls.Select(call => call.Method), Is.EqualTo(new[] { "GetAccounts", "GetMarginAttributes", "GetPositions", "GetInfo" }));
        Assert.That(_broker.Calls.Select(call => call.Headers["authorization"]), Is.EqualTo(new[] { $"Bearer {Token}", $"Bearer {Token}", $"Bearer {Token}", "Bearer t.other-token" }));
        Assert.That(_broker.Calls.Select(call => call.Headers["x-app-name"]).Distinct(), Is.EqualTo(new[] { "profit-fox-test" }));
        Assert.That(_broker.Calls.Select(call => call.Deadline - DateTime.UtcNow), Has.All.LessThan(TimeSpan.FromMilliseconds(500)), "every call has the deadline of the settings");
        Assert.That(((GetMarginAttributesRequest)_broker.CallsOf("GetMarginAttributes").Single().Request).AccountId, Is.EqualTo(Account));
        Assert.That(((PositionsRequest)_broker.CallsOf("GetPositions").Single().Request).AccountId, Is.EqualTo(Account));
    }

    [Test]
    public async Task The_accounts_come_with_their_kind_status_and_the_three_levels_of_access()
    {
        _broker.Accounts(
            FakeTInvest.Broker(Account, "Брокерский счёт"),
            FakeTInvest.Broker("2000654321", "ИИС", AccountType.TinkoffIis, AccessLevel.AccountAccessLevelReadOnly),
            FakeTInvest.Broker("2000777777", "Копилка", AccountType.InvestBox, AccessLevel.AccountAccessLevelNoAccess, AccountStatus.New),
            FakeTInvest.Broker("2000888888", "Вклад", AccountType.Deposit, AccessLevel.AccountAccessLevelUnspecified, AccountStatus.Closed));

        IReadOnlyList<BrokerAccountInfo> accounts = await _client.AccountsAsync(Token, CancellationToken.None);

        Assert.That(accounts, Is.EqualTo(new[]
        {
            new BrokerAccountInfo(Account, "Брокерский счёт", BrokerAccountKind.Broker, BrokerAccountStatus.Open, BrokerAccess.Full),
            new BrokerAccountInfo("2000654321", "ИИС", BrokerAccountKind.Iis, BrokerAccountStatus.Open, BrokerAccess.ReadOnly),
            new BrokerAccountInfo("2000777777", "Копилка", BrokerAccountKind.InvestBox, BrokerAccountStatus.New, BrokerAccess.None),
            new BrokerAccountInfo("2000888888", "Вклад", BrokerAccountKind.Other, BrokerAccountStatus.Closed, BrokerAccess.None)
        }));
    }

    // Second round of the review, finding 7: a token that cannot go into a header — a space, a line break, a control, a letter
    // beyond ASCII — never reaches the channel, and nothing that could carry the value of the header is written down.
    [TestCase("t.token value-never-shown")]
    [TestCase("t.token\nvalue-never-shown")]
    [TestCase("t.token\r\nx-injected: value-never-shown")]
    [TestCase("t.token\u0000value-never-shown")]
    [TestCase("t.токен-value-never-shown")]
    public void A_token_that_cannot_go_into_a_header_is_rejected_before_the_call_and_never_written_down(string token)
    {
        ExchangeKeyRejectedException accounts = Assert.ThrowsAsync<ExchangeKeyRejectedException>(() => _client.AccountsAsync(token, CancellationToken.None))!;
        ExchangeKeyRejectedException margin = Assert.ThrowsAsync<ExchangeKeyRejectedException>(() => _client.MarginAsync(token, Account, CancellationToken.None))!;
        ExchangeKeyRejectedException free = Assert.ThrowsAsync<ExchangeKeyRejectedException>(() => _client.FreeAsync(token, Account, CancellationToken.None))!;
        ExchangeKeyRejectedException tariff = Assert.ThrowsAsync<ExchangeKeyRejectedException>(() => _client.TariffAsync(token, CancellationToken.None))!;

        Assert.That(accounts.Message, Is.EqualTo("Т-Инвест не примет токен: в нём пробел, перевод строки или буква не из ASCII"));
        Assert.That(_broker.Calls, Is.Empty, "no call went over the channel");
        Assert.That(new[] { accounts, margin, free, tariff }.Select(refused => refused.ToString()), Has.None.Contains("value-never-shown"));
        Assert.That(_log.Entries.Select(entry => entry.Message), Has.None.Contains("value-never-shown"));
    }

    // Spec «Доступ запрещён».
    [TestCase(StatusCode.Unauthenticated)]
    [TestCase(StatusCode.PermissionDenied)]
    public void A_token_T_Invest_does_not_take_is_rejected_with_the_number_of_the_broker(StatusCode status)
    {
        _broker.Refuse("GetAccounts", status, "40003");

        ExchangeKeyRejectedException refused = Assert.ThrowsAsync<ExchangeKeyRejectedException>(() => _client.AccountsAsync(Token, CancellationToken.None))!;

        Assert.That(refused.Message, Is.EqualTo("Т-Инвест не принимает токен (код 40003)"));
        Assert.That(refused.ToString(), Does.Not.Contain(Token).And.Not.Contain(FakeTInvest.BrokerText));
        Assert.That(_log.Entries.Single().Message, Is.EqualTo($"T-Invest refused GetAccounts: {status}, code 40003"));
    }

    // Second round of the review, finding 3, as the third round tells it (finding 1): an HTTP 401 or 403 that is not an answer
    // of gRPC — a page of a proxy, a CDN or a WAF — is not a token T-Invest rejects: the broker is unavailable. It is told by
    // the detail Grpc.Net.Client itself writes for such an answer, not by a number missing in it.
    [TestCase(401, StatusCode.Unauthenticated)]
    [TestCase(403, StatusCode.PermissionDenied)]
    public void A_page_of_HTML_with_401_or_403_is_unavailable_not_a_rejected_token(int http, StatusCode status)
    {
        _broker.Html("GetAccounts", http);

        ExchangeException refused = Assert.ThrowsAsync<ExchangeUnavailableException>(() => _client.AccountsAsync(Token, CancellationToken.None))!;

        Assert.That(refused.ToString(), Does.Not.Contain(Token).And.Not.Contain(FakeTInvest.BrokerText));
        Assert.That(_log.Entries.Single().Message, Is.EqualTo($"T-Invest is unavailable for GetAccounts: {status}, an HTTP {http} answer that is not gRPC, not an answer of T-Invest"));
    }

    // What the rule above stands on: the detail of the status Grpc.Net.Client of this repository makes of a real HTTP 401 or
    // 403 page. Should another version of the package word it otherwise, this test tells before the owner does.
    [TestCase(401, StatusCode.Unauthenticated)]
    [TestCase(403, StatusCode.PermissionDenied)]
    public void The_channel_writes_its_own_detail_for_an_HTTP_answer_that_is_not_gRPC(int http, StatusCode status)
    {
        _broker.Html("GetAccounts", http);
        var users = new UsersService.UsersServiceClient(_channel.Channel);

        RpcException refused = Assert.ThrowsAsync<RpcException>(async () => await users.GetAccountsAsync(new GetAccountsRequest(), deadline: DateTime.UtcNow.AddSeconds(5)))!;

        Assert.That(refused.StatusCode, Is.EqualTo(status));
        Assert.That(refused.Status.Detail, Is.EqualTo($"Bad gRPC response. HTTP status code: {http}"));
        Assert.That(refused.Status.Detail, Does.StartWith(TInvestAccountClient.NotGrpc));
    }

    // Third round of the review, finding 1: whether T-Invest always puts a number into the detail is not known (task 7.2). A
    // refusal of the token whose detail is a text, or empty, is still T-Invest refusing the token — «код —» —, not a broker
    // that does not answer; the text of the detail goes neither to the journal nor to the exception.
    [TestCase(StatusCode.Unauthenticated, "Authentication token is missing or invalid")]
    [TestCase(StatusCode.PermissionDenied, "Authentication token is missing or invalid")]
    [TestCase(StatusCode.Unauthenticated, FakeTInvest.BrokerText)]
    [TestCase(StatusCode.PermissionDenied, "")]
    [TestCase(StatusCode.Unauthenticated, "Bad token. HTTP status code: 401")]
    public void A_refusal_of_the_token_without_the_number_of_the_broker_is_a_rejected_token_without_a_code(StatusCode status, string detail)
    {
        _broker.Refuse("GetAccounts", status, detail).Refuse("GetMarginAttributes", status, detail);

        ExchangeKeyRejectedException accounts = Assert.ThrowsAsync<ExchangeKeyRejectedException>(() => _client.AccountsAsync(Token, CancellationToken.None))!;
        ExchangeKeyRejectedException margin = Assert.ThrowsAsync<ExchangeKeyRejectedException>(() => _client.MarginAsync(Token, Account, CancellationToken.None))!;

        Assert.That(accounts.Message, Is.EqualTo("Т-Инвест не принимает токен (код —)"));
        Assert.That(margin.Message, Is.EqualTo("Т-Инвест не принимает токен (код —)"));
        Assert.That(_log.Entries.Select(entry => entry.Message), Is.EqualTo(new[] { $"T-Invest refused GetAccounts: {status}, code —", $"T-Invest refused GetMarginAttributes: {status}, code —" }));
        if (detail.Length > 0)
        {
            Assert.That(_log.Entries.Select(entry => entry.Message).Append(accounts.ToString()).Append(margin.ToString()), Has.None.Contains(detail));
        }
    }

    // Design.md, decision 5: the statuses of a broker that may answer later.
    [TestCase(StatusCode.Unavailable)]
    [TestCase(StatusCode.Internal)]
    [TestCase(StatusCode.Aborted)]
    [TestCase(StatusCode.DeadlineExceeded)]
    [TestCase(StatusCode.ResourceExhausted)]
    public void A_broker_that_may_answer_later_is_unavailable(StatusCode status)
    {
        _broker.Refuse("GetAccounts", status, "80002");

        ExchangeUnavailableException refused = Assert.ThrowsAsync<ExchangeUnavailableException>(() => _client.AccountsAsync(Token, CancellationToken.None))!;

        Assert.That(refused.ToString(), Does.Not.Contain(Token).And.Not.Contain(FakeTInvest.BrokerText));
        Assert.That(_log.Entries.Single().Message, Does.StartWith(status == StatusCode.DeadlineExceeded ? "T-Invest is unavailable for GetAccounts: DeadlineExceeded" : $"T-Invest is unavailable for GetAccounts: {status}, code 80002"));
    }

    // Spec «Т-Инвест молчит»: the call gives up at its deadline, not when the broker answers.
    [Test]
    public void A_silent_broker_is_unavailable_at_the_deadline_of_the_call()
    {
        _broker.Silent("GetAccounts", TimeSpan.FromSeconds(30));
        var watch = Stopwatch.StartNew();

        Assert.ThrowsAsync<ExchangeUnavailableException>(() => _client.AccountsAsync(Token, CancellationToken.None));

        Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
        Assert.That(_log.Entries.Single().Message, Does.StartWith("T-Invest is unavailable for GetAccounts: DeadlineExceeded"));
    }

    [Test]
    public void A_silent_margin_trading_is_unavailable_at_the_deadline_too()
    {
        _broker.Silent("GetMarginAttributes", TimeSpan.FromSeconds(30));

        Assert.ThrowsAsync<ExchangeUnavailableException>(() => _client.MarginAsync(Token, Account, CancellationToken.None));
    }

    [Test]
    public void A_call_the_bench_cancels_is_a_cancellation_not_a_refusal()
    {
        _broker.Silent("GetPositions", TimeSpan.FromSeconds(30));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        Assert.That(() => _client.FreeAsync(Token, Account, cancellation.Token), Throws.InstanceOf<OperationCanceledException>());
        Assert.That(_log.Entries, Is.Empty);
    }

    [Test]
    public void Another_refusal_is_a_refusal_of_the_exchange_with_its_status_and_number()
    {
        _broker.Refuse("GetInfo", StatusCode.NotFound, "50002");

        ExchangeException refused = Assert.ThrowsAsync<ExchangeException>(() => _client.TariffAsync(Token, CancellationToken.None))!;

        Assert.That(refused, Is.Not.InstanceOf<ExchangeUnavailableException>().And.Not.InstanceOf<ExchangeKeyRejectedException>());
        Assert.That(refused.Message, Is.EqualTo("Т-Инвест отказал в GetInfo: NotFound, код 50002"));
    }

    [Test]
    public void A_detail_that_is_not_a_number_is_not_told()
    {
        _broker.Refuse("GetInfo", StatusCode.NotFound, $"{FakeTInvest.BrokerText} {Token}");

        ExchangeException refused = Assert.ThrowsAsync<ExchangeException>(() => _client.TariffAsync(Token, CancellationToken.None))!;

        Assert.That(refused.Message, Is.EqualTo("Т-Инвест отказал в GetInfo: NotFound, код —"));
    }

    // Spec «Маржинальная включена», «Маржинальная выключена», «Ответ непонятен».
    [Test]
    public async Task The_margin_attributes_are_on_the_number_30051_is_off_and_another_refusal_is_not_known()
    {
        Assert.That(await _client.MarginAsync(Token, Account, CancellationToken.None), Is.EqualTo(MarginTrading.Enabled));

        _broker.Refuse("GetMarginAttributes", StatusCode.InvalidArgument, "30051");
        Assert.That(await _client.MarginAsync(Token, Account, CancellationToken.None), Is.EqualTo(MarginTrading.Disabled));

        _broker.Refuse("GetMarginAttributes", StatusCode.FailedPrecondition, "30051");
        Assert.That(await _client.MarginAsync(Token, Account, CancellationToken.None), Is.EqualTo(MarginTrading.Disabled), "the number decides, not the status");

        _broker.Refuse("GetMarginAttributes", StatusCode.InvalidArgument, "30052");
        Assert.That(await _client.MarginAsync(Token, Account, CancellationToken.None), Is.EqualTo(MarginTrading.Unknown));
        Assert.That(_log.Entries.Single().Message, Is.EqualTo("T-Invest refused GetMarginAttributes: InvalidArgument, code 30052; the margin trading is not known"));
    }

    // Second round of the review, finding 5: the number 30051 decides, whatever gRPC status it comes with — except
    // DEADLINE_EXCEEDED, which the channel (ThrowOperationCanceledOnCancellation) gives as a cancellation without the detail:
    // the number is not seen, and the broker is unavailable.
    [TestCase(StatusCode.InvalidArgument)]
    [TestCase(StatusCode.FailedPrecondition)]
    [TestCase(StatusCode.NotFound)]
    [TestCase(StatusCode.OutOfRange)]
    [TestCase(StatusCode.AlreadyExists)]
    [TestCase(StatusCode.Unimplemented)]
    [TestCase(StatusCode.Unknown)]
    [TestCase(StatusCode.DataLoss)]
    [TestCase(StatusCode.Unauthenticated)]
    [TestCase(StatusCode.PermissionDenied)]
    [TestCase(StatusCode.Unavailable)]
    [TestCase(StatusCode.Internal)]
    [TestCase(StatusCode.Aborted)]
    [TestCase(StatusCode.ResourceExhausted)]
    public async Task The_number_30051_is_margin_trading_off_with_any_status(StatusCode status)
    {
        _broker.Refuse("GetMarginAttributes", status, TInvestAccountClient.MarginUnavailable);

        Assert.That(await _client.MarginAsync(Token, Account, CancellationToken.None), Is.EqualTo(MarginTrading.Disabled));
        Assert.That(_log.Entries, Is.Empty);
    }

    [Test]
    public void The_number_30051_with_DEADLINE_EXCEEDED_is_not_seen_and_the_broker_is_unavailable()
    {
        _broker.Refuse("GetMarginAttributes", StatusCode.DeadlineExceeded, TInvestAccountClient.MarginUnavailable);

        Assert.ThrowsAsync<ExchangeUnavailableException>(() => _client.MarginAsync(Token, Account, CancellationToken.None));
    }

    // Spec «Т-Инвест не ответил при добавлении»: a broker that did not answer is not an unknown margin trading.
    [Test]
    public void A_broker_that_did_not_answer_or_rejects_the_token_is_no_answer_of_the_margin_trading()
    {
        _broker.Refuse("GetMarginAttributes", StatusCode.Unavailable, "");
        Assert.ThrowsAsync<ExchangeUnavailableException>(() => _client.MarginAsync(Token, Account, CancellationToken.None));

        _broker.Refuse("GetMarginAttributes", StatusCode.Unauthenticated, "40003");
        Assert.ThrowsAsync<ExchangeKeyRejectedException>(() => _client.MarginAsync(Token, Account, CancellationToken.None));
    }

    // Spec «Рубли показаны».
    [Test]
    public async Task The_free_roubles_are_the_money_less_the_blocked()
    {
        _broker.Positions(151000.50m, 1000.00m);
        Assert.That(await _client.FreeAsync(Token, Account, CancellationToken.None), Is.EqualTo(new TInvestFree(150000.50m)));

        _broker.Positions(1250.4m);
        Assert.That(await _client.FreeAsync(Token, Account, CancellationToken.None), Is.EqualTo(new TInvestFree(1250.4m)), "no blocked roubles");

        _broker.Answer("GetPositions", new PositionsResponse
        {
            Money = { new MoneyValue { Currency = "usd", Units = 10 }, new MoneyValue { Currency = "RUB", Units = 99, Nano = 990_000_000 } },
            Blocked = { new MoneyValue { Currency = "usd", Units = 5 } }
        });
        Assert.That(await _client.FreeAsync(Token, Account, CancellationToken.None), Is.EqualTo(new TInvestFree(99.99m)), "only the roubles count");
    }

    // Spec «Идёт пересчёт лимитов».
    [Test]
    public async Task While_the_limits_load_there_is_no_number()
    {
        _broker.Positions(151000.50m, limitsLoading: true);

        TInvestFree free = await _client.FreeAsync(Token, Account, CancellationToken.None);

        Assert.That(free.Recounting, Is.True);
        Assert.That(free, Is.EqualTo(TInvestFree.LimitsLoading));
    }

    [Test]
    public void No_line_of_roubles_is_a_refusal_not_nought()
    {
        _broker.Positions(null);

        ExchangeException refused = Assert.ThrowsAsync<ExchangeException>(() => _client.FreeAsync(Token, Account, CancellationToken.None))!;

        Assert.That(refused.Message, Is.EqualTo("Т-Инвест не прислал рубли счёта"));
    }

    // Spec «Тариф рядом».
    [Test]
    public async Task The_tariff_is_the_name_T_Invest_gives_and_none_when_it_gives_none()
    {
        _broker.Answer("GetInfo", new GetInfoResponse { Tariff = "trader" });
        Assert.That(await _client.TariffAsync(Token, CancellationToken.None), Is.EqualTo("trader"));

        _broker.Answer("GetInfo", new GetInfoResponse());
        Assert.That(await _client.TariffAsync(Token, CancellationToken.None), Is.Null);
    }
}
