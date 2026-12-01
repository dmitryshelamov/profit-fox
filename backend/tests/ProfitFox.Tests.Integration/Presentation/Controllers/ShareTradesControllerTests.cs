using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Presentation.Contracts.Trades;
using ProfitFox.Tests.Integration.Application.Commands.Trades;
using ProfitFox.Tests.Integration.MarketData;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change edit-share-trade-stop-and-end (design.md, decisions 1 and 4): <c>/api/trades/{id}/stop</c> and
///     <c>/api/trades/{id}/until</c> of a trade on a share on the test API with the broker in memory.
/// </summary>
[NonParallelizable]
public sealed class ShareTradesControllerTests
{
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    private MarketDataServer _market = null!;
    private ShareCommandBench _bench = null!;
    private BenchTestApplication _api = null!;

    [SetUp]
    public async Task Start()
    {
        _bench = await ShareCommandBench.Start();
        _market = await MarketDataServer.Start();
        _api = new BenchTestApplication(_market, overrides: _bench.Use);
    }

    [TearDown]
    public async Task Stop()
    {
        await _api.DisposeAsync();
        await _market.DisposeAsync();
        await _bench.DisposeAsync();
    }

    // Task 2.4: «Сохранить стоп» of a share answers its window with the stop by hand on the step of the share, 409 with the
    // refusal; the plan stays refused.
    [Test]
    public async Task The_stop_of_a_share_is_set_by_hand_and_a_stop_past_the_price_answers_409()
    {
        Trade trade = await _bench.Open();

        HttpResponseMessage set = await _api.Http.PutAsJsonAsync($"/api/trades/{trade.Id}/stop", new SetTradeHandStopRequest(68.02m));
        HttpResponseMessage past = await _api.Http.PutAsJsonAsync($"/api/trades/{trade.Id}/stop", new SetTradeHandStopRequest(68.70m));
        HttpResponseMessage plan = await _api.Http.PutAsJsonAsync($"/api/trades/{trade.Id}/plan", new ChangeTradePlanRequest([], null, null));

        TradeResponse window = (await set.Content.ReadFromJsonAsync<TradeResponse>(Json))!;
        string pastText = await past.Content.ReadAsStringAsync();
        string planText = await plan.Content.ReadAsStringAsync();
        Assert.Multiple(() =>
        {
            Assert.That(set.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((window.Exchange, window.Stop, window.StopSource, window.StopMoved), Is.EqualTo(("tinvest", 68.00m, "hand", true)));
            Assert.That(past.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(pastText, Does.Contain("Стоп лонга должен быть ниже цены 68.6."));
            Assert.That(plan.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(planText, Does.Contain("У сделки по акции плана фиксации прибыли нет."));
        });
    }

    // Task 2.4: «Вернуть к риску» of a share answers its window with the stop of the risk of T-Invest; without a stop by hand,
    // 409.
    [Test]
    public async Task The_return_to_the_risk_of_a_share_answers_its_window_and_without_a_stop_by_hand_409()
    {
        Trade trade = await _bench.Open();

        HttpResponseMessage notByHand = await _api.Http.DeleteAsync($"/api/trades/{trade.Id}/stop");
        await _api.Http.PutAsJsonAsync($"/api/trades/{trade.Id}/stop", new SetTradeHandStopRequest(67.00m));
        HttpResponseMessage back = await _api.Http.DeleteAsync($"/api/trades/{trade.Id}/stop");

        TradeResponse window = (await back.Content.ReadFromJsonAsync<TradeResponse>(Json))!;
        string notByHandText = await notByHand.Content.ReadAsStringAsync();
        Assert.Multiple(() =>
        {
            Assert.That(notByHand.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(notByHandText, Does.Contain("У сделки нет стопа руками."));
            Assert.That(back.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            // The limit 3 % of the set of T-Invest from 68.40 is 66.348; the stop of the idea 67.70 is nearer.
            Assert.That((window.Stop, window.StopSource), Is.EqualTo((67.70m, "idea")));
        });
    }

}
