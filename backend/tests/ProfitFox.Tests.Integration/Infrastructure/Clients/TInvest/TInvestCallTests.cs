using Grpc.Core;

using Microsoft.Extensions.Logging;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Infrastructure.Clients.TInvest;
using ProfitFox.Tests.Integration.Exchange;

using Tinkoff.InvestApi.V1;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.TInvest;

/// <summary>
///     Change take-moex-idea-trades, task 5.2 (design.md, decision 14): the wrapper of the unary calls over the fake T-Invest —
///     the headers, the deadline of <c>TInvest:CallTimeout</c>, and each row of the table of the answers of the broker for a
///     market order; a call the bench cancels is no refusal. Neither the token nor the text of the broker reaches the journal.
/// </summary>
[NonParallelizable]
public sealed class TInvestCallTests
{
    private TInvestRig _rig = null!;

    private static BrokerOrder Buy(Guid? request = null)
    {
        return new BrokerOrder(TInvestRig.Uid, TradeSide.Long, 3, request ?? Guid.NewGuid(), false);
    }

    [SetUp]
    public async Task Start()
    {
        _rig = await TInvestRig.Start(callTimeout: TimeSpan.FromMilliseconds(700));
    }

    [TearDown]
    public async Task Stop()
    {
        await _rig.DisposeAsync();
        // Spec «Токен в журнале»: neither the token nor the text of the broker is in any record of any test.
        Assert.That(_rig.Log.Entries.Select(entry => entry.Message), Has.None.Contains(TInvestRig.Token).And.None.Contains(FakeTInvest.BrokerText));
    }

    [Test]
    public async Task Every_call_carries_the_token_the_name_of_the_application_and_the_deadline_of_the_settings()
    {
        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(), CancellationToken.None);

        (string _, IReadOnlyDictionary<string, string> headers, _, DateTime deadline) = _rig.Broker.CallsOf("PostOrder").Single();
        Assert.That(headers["authorization"], Is.EqualTo($"Bearer {TInvestRig.Token}"));
        Assert.That(headers["x-app-name"], Is.EqualTo("profit-fox-test"));
        Assert.That(deadline - DateTime.UtcNow, Is.LessThan(TimeSpan.FromMilliseconds(700)));
    }

    // Row «Успех».
    [Test]
    public async Task A_market_order_the_broker_takes_is_accepted_with_the_number_of_its_order()
    {
        var request = Guid.NewGuid();

        ExchangeAnswer answer = await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(request), CancellationToken.None);

        Assert.That(answer.Kind, Is.EqualTo(ExchangeAnswerKind.Accepted));
        Assert.That(answer.OrderId, Is.EqualTo(_rig.Broker.OrderIdOf(TInvestRig.Account, request.ToString())));
    }

    // Rows «UNAVAILABLE, INTERNAL, ABORTED, DEADLINE_EXCEEDED»: the outcome is not known, so it is not a refusal.
    [TestCase(StatusCode.Unavailable)]
    [TestCase(StatusCode.Internal)]
    [TestCase(StatusCode.Aborted)]
    [TestCase(StatusCode.DeadlineExceeded)]
    public async Task A_status_after_which_the_outcome_is_not_known_is_a_temporary_answer_with_the_code_unknown(StatusCode status)
    {
        _rig.Broker.Refuse("PostOrder", status, "");

        ExchangeAnswer answer = await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(), CancellationToken.None);

        Assert.That((answer.Kind, answer.Code), Is.EqualTo((ExchangeAnswerKind.Temporary, ShareBrokerCodes.Unknown)));
    }

    // Row «нет ответа до дедлайна»: the order may be at the broker all the same.
    [Test]
    public async Task No_answer_before_the_deadline_is_a_temporary_answer_with_the_code_unknown_and_the_retry_finds_the_order_the_broker_took()
    {
        _rig.Broker.SilentAfterDoing("PostOrder", TimeSpan.FromSeconds(5));
        var request = Guid.NewGuid();

        ExchangeAnswer silent = await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(request), CancellationToken.None);
        BrokerOrderState? found = await _rig.Shares.OrderStateAsync(TInvestRig.Credentials, request, TInvestRig.Lot, CancellationToken.None);

        Assert.That((silent.Kind, silent.Code), Is.EqualTo((ExchangeAnswerKind.Temporary, ShareBrokerCodes.Unknown)));
        Assert.That(_rig.Broker.OrdersOf(TInvestRig.Account), Has.Count.EqualTo(1), "the order is at the broker");
        Assert.That(found?.Update.State, Is.EqualTo(ExchangeOrderState.Filled), "the read by the key of the request finds it");
    }

    // Rows «30057 и GetOrderState находит заявку»: accepted before.
    [Test]
    public async Task A_repeated_request_the_broker_took_before_is_a_duplicate_with_the_number_of_its_order()
    {
        var request = Guid.NewGuid();
        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(request), CancellationToken.None);

        ExchangeAnswer answer = await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(request), CancellationToken.None);

        Assert.That((answer.Kind, answer.Code), Is.EqualTo((ExchangeAnswerKind.Duplicate, ShareBrokerCodes.Duplicate)));
        Assert.That(answer.OrderId, Is.EqualTo(_rig.Broker.OrderIdOf(TInvestRig.Account, request.ToString())));
        Assert.That(_rig.Broker.OrdersOf(TInvestRig.Account), Has.Count.EqualTo(1), "no second order");
        Assert.That(((GetOrderStateRequest)_rig.Broker.CallsOf("GetOrderState").Single().Request).OrderIdType, Is.EqualTo(OrderIdType.Request));
    }

    // Row «30057, а GetOrderState отвечает "не найдена"».
    [Test]
    public async Task A_repeat_the_broker_does_not_show_yet_is_temporary_with_the_code_30057()
    {
        _rig.Broker.Refuse("PostOrder", StatusCode.InvalidArgument, "30057");

        ExchangeAnswer answer = await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(), CancellationToken.None);

        Assert.That((answer.Kind, answer.Code), Is.EqualTo((ExchangeAnswerKind.Temporary, "30057")));
    }

    // Row «RESOURCE_EXHAUSTED».
    [Test]
    public void The_limit_of_requests_pauses_the_group_and_is_no_answer_of_the_write()
    {
        _rig.Broker.RateLimited("PostOrder", 30);

        ExchangePausedException paused = Assert.ThrowsAsync<ExchangePausedException>(() => _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(), CancellationToken.None))!;

        Assert.That(paused.Group, Is.EqualTo("Orders"));
        Assert.That(paused.RetryAt - _rig.Time.GetUtcNow(), Is.InRange(TimeSpan.FromSeconds(28), TimeSpan.FromSeconds(30)));
    }

    // Row «UNAUTHENTICATED, PERMISSION_DENIED».
    [TestCase(StatusCode.Unauthenticated)]
    [TestCase(StatusCode.PermissionDenied)]
    public void A_token_the_broker_does_not_take_is_a_rejected_key_for_a_write_and_for_a_read(StatusCode status)
    {
        _rig.Broker.Refuse("PostOrder", status, "40003").Refuse("GetLastPrices", status, "40003");

        ExchangeKeyRejectedException write = Assert.ThrowsAsync<ExchangeKeyRejectedException>(() => _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(), CancellationToken.None))!;
        ExchangeKeyRejectedException read = Assert.ThrowsAsync<ExchangeKeyRejectedException>(() => _rig.Shares.LastPriceAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None))!;

        Assert.That(write.Message, Is.EqualTo("Т-Инвест не принимает токен (код 40003)"));
        Assert.That(read.Exchange, Is.EqualTo(ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange.TInvest));
    }

    // Row «30098, 30099».
    [TestCase("30098", "сессия закрыта (код 30098)")]
    [TestCase("30099", "цена вне разрешённого коридора (код 30099)")]
    public async Task The_session_closed_and_the_price_out_of_the_band_are_temporary_with_their_code(string code, string reason)
    {
        _rig.Broker.Refuse("PostOrder", StatusCode.InvalidArgument, code);

        ExchangeAnswer answer = await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(), CancellationToken.None);

        Assert.That((answer.Kind, answer.Code, answer.Reason), Is.EqualTo((ExchangeAnswerKind.Temporary, code, reason)));
    }

    // Row «отказ с решением» for every number of the row.
    [TestCase("30034")]
    [TestCase("30042")]
    [TestCase("30051")]
    [TestCase("30052")]
    [TestCase("30079")]
    [TestCase("30015")]
    [TestCase("30016")]
    [TestCase("30080")]
    [TestCase("30017")]
    [TestCase("30018")]
    [TestCase("30100")]
    [TestCase("30078")]
    public async Task A_refusal_with_the_decision_of_the_broker_is_refused_with_its_code_and_the_phrase_of_the_bench(string code)
    {
        _rig.Broker.Refuse("PostOrder", StatusCode.InvalidArgument, code);

        ExchangeAnswer answer = await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(), CancellationToken.None);

        Assert.That((answer.Kind, answer.Code), Is.EqualTo((ExchangeAnswerKind.Refused, code)));
        Assert.That(answer.Reason, Is.EqualTo(TInvestRefusals.Reason(code)).And.Contain($"(код {code})"));
    }

    // Spec «Отказ с кодом».
    [Test]
    public async Task A_broker_that_says_the_share_is_not_available_cancels_the_entry_with_the_phrase_and_the_code()
    {
        _rig.Broker.Refuse("PostOrder", StatusCode.FailedPrecondition, "30079");

        ExchangeAnswer answer = await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(), CancellationToken.None);

        Assert.That(answer.Reason, Is.EqualTo("инструмент сейчас недоступен для торгов (код 30079)"));
    }

    // Row «Иной код или статус», spec «Неизвестный код».
    [Test]
    public async Task A_number_the_bench_does_not_know_is_a_refusal_for_good_with_the_number_in_the_reason()
    {
        _rig.Broker.Refuse("PostOrder", StatusCode.InvalidArgument, "39999");

        ExchangeAnswer answer = await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(), CancellationToken.None);

        Assert.That((answer.Kind, answer.Code, answer.Reason), Is.EqualTo((ExchangeAnswerKind.Refused, "39999", "брокер отказал, код 39999")));
    }

    [Test]
    public async Task A_status_without_a_number_is_a_refusal_for_good_named_by_its_status_and_the_text_of_the_broker_is_not_told()
    {
        _rig.Broker.Refuse("PostOrder", StatusCode.InvalidArgument, "the text of the broker: not enough money");

        ExchangeAnswer answer = await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(), CancellationToken.None);

        Assert.That((answer.Kind, answer.Code, answer.Reason), Is.EqualTo((ExchangeAnswerKind.Refused, "InvalidArgument", "брокер отказал, код InvalidArgument")));
    }

    // Second round of the review, finding 3: a write answered by a status without the number of the broker — a proxy's
    // HTTP 500 (Unknown), a reset stream (Cancelled), a resource of the server — may have gone; only InvalidArgument and
    // FailedPrecondition without a number are a refusal for good.
    [TestCase(StatusCode.Unknown)]
    [TestCase(StatusCode.Cancelled)]
    [TestCase(StatusCode.NotFound)]
    [TestCase(StatusCode.Unimplemented)]
    [TestCase(StatusCode.OutOfRange)]
    [TestCase(StatusCode.DataLoss)]
    public async Task A_write_answered_by_a_status_without_a_number_has_an_unknown_outcome(StatusCode status)
    {
        _rig.Broker.Refuse("PostOrder", status, "");

        ExchangeAnswer answer = await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(), CancellationToken.None);

        Assert.That((answer.Kind, answer.Code), Is.EqualTo((ExchangeAnswerKind.Temporary, ShareBrokerCodes.Unknown)));
    }

    [TestCase(StatusCode.FailedPrecondition)]
    public async Task A_write_refused_by_a_failed_precondition_without_a_number_is_a_refusal_for_good(StatusCode status)
    {
        _rig.Broker.Refuse("PostOrder", status, "");

        ExchangeAnswer answer = await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(), CancellationToken.None);

        Assert.That((answer.Kind, answer.Code), Is.EqualTo((ExchangeAnswerKind.Refused, "FailedPrecondition")));
    }

    // The unknown outcome of a read is an unavailable broker; a refusal of a read is an exception with the number.
    [Test]
    public void A_read_that_is_not_answered_is_an_unavailable_broker_and_a_refused_read_names_the_number()
    {
        _rig.Broker.Refuse("GetLastPrices", StatusCode.Unavailable, "").Refuse("GetTradingStatus", StatusCode.InvalidArgument, "30079");

        ExchangeUnavailableException unavailable = Assert.ThrowsAsync<ExchangeUnavailableException>(() => _rig.Shares.LastPriceAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None))!;
        ExchangeException refused = Assert.ThrowsAsync<ExchangeException>(() => _rig.Shares.TradingStatusAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None))!;

        Assert.That(unavailable.Message, Is.EqualTo("T-Invest is unavailable: Unavailable"));
        Assert.That(refused.Message, Is.EqualTo("Т-Инвест отказал в GetTradingStatus: инструмент сейчас недоступен для торгов (код 30079)"));
        Assert.That(refused.Exchange, Is.EqualTo(ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange.TInvest));
    }

    [Test]
    public void A_read_that_is_not_answered_before_the_deadline_is_an_unavailable_broker()
    {
        _rig.Broker.Silent("GetLastPrices", TimeSpan.FromSeconds(5));

        ExchangeUnavailableException unavailable = Assert.ThrowsAsync<ExchangeUnavailableException>(() => _rig.Shares.LastPriceAsync(TInvestRig.Credentials, TInvestRig.Uid, CancellationToken.None))!;

        Assert.That(unavailable.Message, Is.EqualTo("T-Invest is unavailable: DeadlineExceeded"));
    }

    // An HTTP page of a proxy is no answer of the broker: the outcome of a write is not known.
    [Test]
    public async Task A_page_of_a_proxy_in_place_of_the_answer_is_an_unknown_outcome_for_a_write()
    {
        _rig.Broker.Html("PostOrder", 403);

        ExchangeAnswer answer = await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(), CancellationToken.None);

        Assert.That((answer.Kind, answer.Code), Is.EqualTo((ExchangeAnswerKind.Temporary, ShareBrokerCodes.Unknown)));
    }

    // Spec «отменённый стендом вызов — OperationCanceledException».
    [Test]
    public void A_call_the_bench_cancels_is_a_cancellation_and_not_a_refusal()
    {
        _rig.Broker.Silent("PostOrder", TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        Assert.CatchAsync<OperationCanceledException>(() => _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(), cancellation.Token));
        Assert.CatchAsync<OperationCanceledException>(() => _rig.Shares.LastPriceAsync(TInvestRig.Credentials, TInvestRig.Uid, new CancellationToken(true)));
    }

    [Test]
    public void A_token_that_cannot_go_into_a_header_is_rejected_before_the_call()
    {
        ExchangeKeyRejectedException rejected = Assert.ThrowsAsync<ExchangeKeyRejectedException>(() => _rig.Shares.PostOrderAsync(ExchangeCredentials.TInvest("t.token value", TInvestRig.Account), Buy(), CancellationToken.None))!;

        Assert.That(rejected.Message, Does.Not.Contain("t.token value"));
        Assert.That(_rig.Broker.Calls, Is.Empty);
    }

    [Test]
    public async Task A_refusal_is_written_to_the_journal_with_its_status_and_number_and_never_with_the_text_of_the_broker()
    {
        _rig.Broker.Refuse("PostOrder", StatusCode.InvalidArgument, "30034");

        await _rig.Shares.PostOrderAsync(TInvestRig.Credentials, Buy(), CancellationToken.None);

        Assert.That(_rig.Log.Entries.Single(), Is.EqualTo((LogLevel.Warning, "T-Invest refused PostOrder: InvalidArgument, code 30034")));
    }
}
