using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Ideas.Enums;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Presentation;
using ProfitFox.Presentation.Contracts.Errors;
using ProfitFox.Presentation.Contracts.Ideas;
using ProfitFox.Presentation.Contracts.Trades;
using ProfitFox.Tests.Integration.Application.Commands.Trades;
using ProfitFox.Tests.Integration.MarketData;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change take-idea-trades, tasks 6.3 and 8.1 (design.md, decision 13): <c>/api/trades</c> on the test API with
///     <see cref="Exchange.FakeBybit" /> — the count and the entry with 201, 404, 422 and 503, the lists of the open and the
///     closed trades with pages and sorting, the close with 409, the trade of an idea in the list of ideas, and the removal of
///     an account with a trade.
/// </summary>
[NonParallelizable]
public sealed partial class TradesControllerTests
{
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    private MarketDataServer _market = null!;
    private TradeBench _bench = null!;
    private BenchTestApplication _api = null!;

    [SetUp]
    public async Task Start()
    {
        _bench = await TradeBench.Start();
        _market = await MarketDataServer.Start();
        _api = new BenchTestApplication(_market, bybit: _bench.Bybit);
    }

    [TearDown]
    public async Task Stop()
    {
        await _api.DisposeAsync();
        await _market.DisposeAsync();
        await _bench.DisposeAsync();
    }

    [Test]
    public async Task The_count_of_an_entry_gives_the_numbers_and_every_check()
    {
        Idea idea = await _bench.Idea();

        EntryPreviewResponse preview = (await (await _api.Http.PostAsJsonAsync("/api/trades/preview", new EntryRequest(idea.Id, null, null))).Content.ReadFromJsonAsync<EntryPreviewResponse>(Json))!;

        Assert.That((preview.Side, preview.Quantity, preview.Stop, preview.StopSource, preview.Passed), Is.EqualTo(("long", 0.4m, (decimal?)231.38m, "idea", true)));
        Assert.That(preview.Checks, Has.Count.EqualTo(19));
        Assert.That((preview.AccountName, preview.Free), Is.EqualTo(("Основной", (decimal?)1250.40m)));
    }

    // Change apply-loss-limit-to-open-trades, task 6.2 (design.md, decision 6): the trades a new limit would give another
    // stop, by the price of Bybit now; a trade waiting for its entry does not close.
    [Test]
    public async Task The_preview_of_a_new_limit_of_the_loss_tells_the_trades_whose_stop_would_change()
    {
        Trade trade = await _bench.Sender.Send(new ProfitFox.Application.Commands.Trades.OpenTrade.OpenTradeCommand((await _bench.Idea()).Id, null, null));

        HttpResponseMessage answer = await _api.Http.GetAsync("/api/trades/settings/loss-limit-preview?percent=2");
        LossLimitPreviewResponse[] rows = (await answer.Content.ReadFromJsonAsync<LossLimitPreviewResponse[]>(Json))!;
        LossLimitPreviewResponse[] same = (await _api.Http.GetFromJsonAsync<LossLimitPreviewResponse[]>("/api/trades/settings/loss-limit-preview?percent=3", Json))!;

        Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(rows, Is.EqualTo(new[] { new LossLimitPreviewResponse(trade.Id, "SOLUSDT", "long", 231.38m, 232.66m, "limit", false, 0m, true) }));
        Assert.That(same, Is.Empty, "the stop of the idea stays within 3 %");
        Assert.That((await _bench.Services.GetRequiredService<ITradeRepository>().FindAsync(trade.Id, CancellationToken.None))!.Stop, Is.EqualTo(231.38m), "nothing is written");
    }

    [Test]
    public async Task A_limit_of_the_loss_out_of_the_rules_is_422_at_its_field()
    {
        HttpResponseMessage wide = await _api.Http.GetAsync("/api/trades/settings/loss-limit-preview?percent=17");
        HttpResponseMessage none = await _api.Http.GetAsync("/api/trades/settings/loss-limit-preview?percent=0");

        Assert.That((wide.StatusCode, none.StatusCode), Is.EqualTo((HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity)));
        Assert.That((await wide.Content.ReadFromJsonAsync<ErrorResponse>(Json))!.Errors.Select(error => (error.Code, error.Field)), Is.EqualTo(new[] { ("TooWide", (string?)"maxLossPercent") }));
        Assert.That((await none.Content.ReadFromJsonAsync<ErrorResponse>(Json))!.Errors.Select(error => (error.Code, error.Field)), Is.EqualTo(new[] { ("Positive", (string?)"maxLossPercent") }));
    }

    // The reason of a close by the limit of the loss in the answers.
    [Test]
    public async Task A_trade_closed_by_the_limit_of_the_loss_has_its_reason_in_the_answer()
    {
        Trade trade = await _bench.Sender.Send(new ProfitFox.Application.Commands.Trades.OpenTrade.OpenTradeCommand((await _bench.Idea()).Id, null, null));
        DateTimeOffset at = DateTimeOffset.UtcNow;
        await _bench.Services.GetRequiredService<ITradeRepository>().ChangeAsync(trade.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("e1", book.Trade.Id, TradeSide.Long, 237.40m, 0.4m, 0.05m, FillKind.Entry, null, at));
            book.Fills.Add(new TradeFill("x1", book.Trade.Id, TradeSide.Short, 233m, 0.4m, 0.05m, FillKind.Exit, TradeCloseReason.LossLimit, at.AddSeconds(5)));
            book.Trade.Apply(book.Fills);
            return true;
        }, ["e1", "x1"], CancellationToken.None);

        TradeResponse read = (await _api.Http.GetFromJsonAsync<TradeResponse>($"/api/trades/{trade.Id}", Json))!;

        Assert.That((read.State, read.CloseReason), Is.EqualTo(("closed", "lossLimit")));
    }

    [Test]
    public async Task An_idea_or_an_account_that_is_not_there_is_404_and_Bybit_that_does_not_answer_is_503()
    {
        Idea idea = await _bench.Idea();

        Assert.That((await _api.Http.PostAsJsonAsync("/api/trades/preview", new EntryRequest(Guid.NewGuid(), null, null))).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await _api.Http.PostAsJsonAsync("/api/trades", new EntryRequest(idea.Id, Guid.NewGuid(), null))).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        _bench.Bybit.Key(TradeBench.MainKey).Unavailable = true;
        Assert.That((await _api.Http.PostAsJsonAsync("/api/trades/preview", new EntryRequest(idea.Id, null, null))).StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
    }

    // 201 with the trade as the list gives it — the moment to the microsecond —, then 422 with the check that failed.
    [Test]
    public async Task An_entry_answers_201_with_the_trade_as_the_list_gives_it_and_a_second_on_the_pair_422()
    {
        Idea idea = await _bench.Idea();

        HttpResponseMessage created = await _api.Http.PostAsJsonAsync("/api/trades", new EntryRequest(idea.Id, null, null));
        HttpResponseMessage second = await _api.Http.PostAsJsonAsync("/api/trades", new EntryRequest(idea.Id, null, null));

        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        TradeResponse trade = (await created.Content.ReadFromJsonAsync<TradeResponse>(Json))!;
        Assert.That(created.Headers.Location!.AbsolutePath, Is.EqualTo($"/api/trades/{trade.Id}"));
        Assert.That((trade.State, trade.Amount, trade.Leverage, trade.AccountName), Is.EqualTo(("pending", 100m, 3, "Основной")));
        TradePageResponse open = (await _api.Http.GetFromJsonAsync<TradePageResponse>("/api/trades?state=open", Json))!;
        Assert.That(JsonSerializer.Serialize(open.Items.Single(), Json), Is.EqualTo(JsonSerializer.Serialize(trade, Json)));
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity));
        EntryRefusedResponse refused = (await second.Content.ReadFromJsonAsync<EntryRefusedResponse>(Json))!;
        Assert.That(refused.Checks, Is.EqualTo(new[] { new EntryCheckResponse("pairTrade", false, "По паре уже есть сделка") }));
    }

    [Test]
    public async Task The_lists_go_by_pages_and_sort_and_a_wrong_field_is_422()
    {
        foreach (string symbol in new[] { "SOLUSDT", "XRPUSDT" })
        {
            Idea idea = symbol == "SOLUSDT" ? await _bench.Idea() : await _bench.Idea(symbol, ProfitFox.Domain.ValueObjects.Graph.Enums.EntrySide.Short, 1.4051, null, null);
            await _api.Http.PostAsJsonAsync("/api/trades", new EntryRequest(idea.Id, null, null));
        }

        TradePageResponse page = (await _api.Http.GetFromJsonAsync<TradePageResponse>("/api/trades?state=open&sort=symbol&direction=desc&pageSize=50", Json))!;
        TradePageResponse closed = (await _api.Http.GetFromJsonAsync<TradePageResponse>("/api/trades?state=closed", Json))!;
        HttpResponseMessage wrong = await _api.Http.GetAsync("/api/trades?sort=nope");

        Assert.That(page.Items.Select(trade => trade.Symbol), Is.EqualTo(new[] { "XRPUSDT", "SOLUSDT" }));
        Assert.That((page.Total, page.Open, page.Closed, closed.Total), Is.EqualTo((2, 2, 0, 0)));
        Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity));
        Assert.That((await wrong.Content.ReadFromJsonAsync<ErrorResponse>(Json))!.Errors.Single().Field, Is.EqualTo("sort"));
    }

    [Test]
    public async Task A_trade_waiting_for_its_entry_does_not_close_409_and_an_unknown_one_404()
    {
        Idea idea = await _bench.Idea();
        TradeResponse trade = (await (await _api.Http.PostAsJsonAsync("/api/trades", new EntryRequest(idea.Id, null, null))).Content.ReadFromJsonAsync<TradeResponse>(Json))!;

        HttpResponseMessage pending = await _api.Http.PostAsync($"/api/trades/{trade.Id}/close", null);
        HttpResponseMessage unknown = await _api.Http.PostAsync($"/api/trades/{Guid.NewGuid()}/close", null);
        HttpResponseMessage resolve = await _api.Http.PostAsync($"/api/trades/{trade.Id}/resolve", null);

        Assert.That((pending.StatusCode, unknown.StatusCode, resolve.StatusCode), Is.EqualTo((HttpStatusCode.Conflict, HttpStatusCode.NotFound, HttpStatusCode.Conflict)));
    }

    // 12.20 (R1): «Разобрана» of a trade whose key Bybit no longer takes answers 409 with the way out, and «без проверки» 200.
    [Test]
    public async Task Resolve_without_a_check_is_offered_by_409_and_taken_by_the_flag()
    {
        Idea idea = await _bench.Idea();
        TradeResponse trade = (await (await _api.Http.PostAsJsonAsync("/api/trades", new EntryRequest(idea.Id, null, null))).Content.ReadFromJsonAsync<TradeResponse>(Json))!;
        await _bench.Services.GetRequiredService<ITradeRepository>().ChangeAsync(trade.Id, null, book =>
        {
            book.Trade.Fail("позиция на бирже больше сделки");
            return true;
        }, null, CancellationToken.None);
        _bench.Bybit.Key(TradeBench.MainKey).Refusal = () => throw new ProfitFox.Application.Exceptions.ExchangeKeyRejectedException("API key is invalid.");

        HttpResponseMessage refused = await _api.Http.PostAsync($"/api/trades/{trade.Id}/resolve", null);
        HttpResponseMessage resolved = await _api.Http.PostAsync($"/api/trades/{trade.Id}/resolve?unchecked=true", null);

        Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        JsonElement problem = (await refused.Content.ReadFromJsonAsync<JsonElement>(Json))!;
        Assert.That(problem.GetProperty("canSkipCheck").GetBoolean(), Is.True);
        Assert.That(problem.GetProperty("detail").GetString(), Does.StartWith("Позицию не проверить: Bybit не принимает ключ аккаунта"));
        Assert.That(resolved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await resolved.Content.ReadFromJsonAsync<TradeResponse>(Json))!.Reason, Does.StartWith("разобрана без проверки"));
    }

    // Spec «Уже в сделке»: the idea with a trade names its state.
    [Test]
    public async Task An_idea_with_a_trade_gives_its_state_in_the_list_of_ideas()
    {
        Idea entered = await _bench.Idea();
        Idea other = await _bench.Idea("XRPUSDT");
        TradeResponse trade = (await (await _api.Http.PostAsJsonAsync("/api/trades", new EntryRequest(entered.Id, null, null))).Content.ReadFromJsonAsync<TradeResponse>(Json))!;

        IdeaPageResponse ideas = (await _api.Http.GetFromJsonAsync<IdeaPageResponse>("/api/ideas?state=open", Json))!;

        Assert.That(ideas.Items.Single(idea => idea.Id == entered.Id).Trade, Is.EqualTo(new IdeaTradeResponse(trade.Id, "pending")));
        Assert.That(ideas.Items.Single(idea => idea.Id == other.Id).Trade, Is.Null);
    }

    // Change take-idea-trades, task 6.3, spec «Открытая сделка» and «Только закрытые сделки».
    [Test]
    public async Task An_account_with_an_open_trade_is_not_removed_409_and_its_closed_trades_keep_its_name()
    {
        Idea idea = await _bench.Idea();
        TradeResponse trade = (await (await _api.Http.PostAsJsonAsync("/api/trades", new EntryRequest(idea.Id, null, null))).Content.ReadFromJsonAsync<TradeResponse>(Json))!;

        HttpResponseMessage refused = await _api.Http.DeleteAsync($"/api/accounts/{_bench.Main.Id}");
        Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));

        await _bench.Services.GetRequiredService<ITradeRepository>().ChangeAsync(trade.Id, null, book =>
        {
            book.Trade.Cancel("вход не ушёл вовремя", DateTimeOffset.UtcNow);
            return true;
        }, null, CancellationToken.None);
        HttpResponseMessage removed = await _api.Http.DeleteAsync($"/api/accounts/{_bench.Main.Id}");

        Assert.That(removed.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        TradePageResponse closed = (await _api.Http.GetFromJsonAsync<TradePageResponse>("/api/trades?state=closed", Json))!;
        Assert.That(closed.Items.Select(item => (item.AccountId, item.AccountName, item.State)), Is.EqualTo(new[] { ((Guid?)null, "Основной", "cancelled") }));
    }

    // Change add-profit-protection, task 7.1: the count of an entry gives the plan in prices.
    [Test]
    public async Task The_count_of_an_entry_gives_the_plan_of_the_protection_of_the_profit()
    {
        await _bench.Services.GetRequiredService<ITradeSettingsRepository>().SaveAsync(
            TradeBench.Limits with { ProfitProtection = true, Profit = new ProfitPlan { BreakevenTrigger = 0.3m, Levels = [new ProfitLevel(1m, 50m), new ProfitLevel(2m, 10m)], TrailingTrigger = 1m, TrailingDistance = 0.5m } },
            CancellationToken.None);
        Idea idea = await _bench.Idea();

        EntryPreviewResponse preview = (await (await _api.Http.PostAsJsonAsync("/api/trades/preview", new EntryRequest(idea.Id, null, null))).Content.ReadFromJsonAsync<EntryPreviewResponse>(Json))!;

        EntryProfitPlanResponse plan = preview.ProfitPlan;
        Assert.Multiple(() =>
        {
            Assert.That((plan.State, plan.BreakevenTrigger, plan.BreakevenTriggerPrice, plan.BreakevenPrice), Is.EqualTo(("planned", (decimal?)0.3m, (decimal?)238.11m, (decimal?)237.67m)));
            Assert.That(plan.Levels, Is.EqualTo(new[]
            {
                new ProfitLevelPriceResponse(1, 1m, 50m, 239.77m, 0.2m, null),
                new ProfitLevelPriceResponse(2, 2m, 10m, 242.15m, 0m, "меньше минимума пары 0.1")
            }));
            Assert.That((plan.TrailingTrigger, plan.TrailingDistance, plan.TrailingActivePrice, plan.TrailingDistancePrice), Is.EqualTo(((decimal?)1m, (decimal?)0.5m, (decimal?)239.77m, (decimal?)1.19m)));
            Assert.That(preview.Passed, Is.True);
        });
    }

    // Spec «Фиксация выключена»: the count says so, with nothing in prices.
    [Test]
    public async Task The_count_of_an_entry_with_the_protection_off_says_it_is_off()
    {
        Idea idea = await _bench.Idea();

        EntryPreviewResponse preview = (await (await _api.Http.PostAsJsonAsync("/api/trades/preview", new EntryRequest(idea.Id, null, null))).Content.ReadFromJsonAsync<EntryPreviewResponse>(Json))!;

        Assert.That((preview.ProfitPlan.State, preview.ProfitPlan.Levels.Count, preview.ProfitPlan.BreakevenPrice), Is.EqualTo(("off", 0, (decimal?)null)));
    }

    // A trade gives the stop in force, whether it is in the breakeven, its levels, its trailing and the share left.
    [Test]
    public async Task A_trade_gives_its_stop_in_force_the_breakeven_its_levels_the_trailing_and_the_share_left()
    {
        Idea idea = await _bench.Idea();
        TradeResponse created = (await (await _api.Http.PostAsJsonAsync("/api/trades", new EntryRequest(idea.Id, null, null))).Content.ReadFromJsonAsync<TradeResponse>(Json))!;
        Assert.That((created.ActiveStop, created.Breakeven, created.Levels.Count, created.Trailing, created.HeldShare), Is.EqualTo((231.38m, false, 0, (string?)null, (decimal?)null)));
        DateTimeOffset at = DateTimeOffset.UtcNow;
        await _bench.Services.GetRequiredService<ITradeRepository>().ChangeAsync(created.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("e1", book.Trade.Id, TradeSide.Long, 237.40m, 0.4m, 0.05m, FillKind.Entry, null, at));
            book.Fills.Add(new TradeFill("m1", book.Trade.Id, TradeSide.Short, 239.77m, 0.2m, 0.01m, FillKind.Exit, TradeCloseReason.Milestone, at.AddSeconds(1)));
            book.Trade.Apply(book.Fills);
            book.Trade.BreakevenStop = 237.67m;
            book.Trade.BreakevenAt = at;
            book.Trade.Trailing = TrailingState.Refused;
            book.Trade.TrailingRefusal = "Bybit: TrailingStop set for Buy position should be lower";
            book.Put(new TradeOrder(book.Trade.Id, 2, TradeOrderPurpose.Milestone, TradeCloseReason.Milestone, 0.2m, TradeOrderStatus.Filled, 1, at, "o-2", null, at, 239.77m, 1));
            book.Put(new TradeOrder(book.Trade.Id, 3, TradeOrderPurpose.Milestone, TradeCloseReason.Milestone, 0m, TradeOrderStatus.Rejected, 0, at, null, "меньше минимума пары 0.1", at, 242.15m, 2));
            return true;
        }, ["e1", "m1"], CancellationToken.None);

        TradeResponse trade = (await _api.Http.GetFromJsonAsync<TradePageResponse>("/api/trades?state=open", Json))!.Items.Single();

        Assert.Multiple(() =>
        {
            Assert.That((trade.Stop, trade.ActiveStop, trade.Breakeven, trade.BreakevenPrice), Is.EqualTo((231.38m, 237.67m, true, (decimal?)237.67m)));
            Assert.That(trade.Levels, Is.EqualTo(new[]
            {
                new TradeLevelResponse(1, 239.77m, 0.2m, "filled", null, null, null),
                new TradeLevelResponse(2, 242.15m, 0m, "rejected", "меньше минимума пары 0.1", null, null)
            }));
            Assert.That((trade.Trailing, trade.TrailingRefusal), Is.EqualTo(((string?)"refused", (string?)"Bybit: TrailingStop set for Buy position should be lower")));
            Assert.That((trade.Held, trade.HeldShare), Is.EqualTo((0.2m, (decimal?)0.5m)));
        });
    }

    // Change add-trade-window, task 3.2 (design.md, decision 5): «Сохранить срок» answers 200 with the new end and the end of
    // the idea, a refusal 409 with its text and a trade that is not there 404; the list and the trade give the end of the idea.
    [Test]
    public async Task Moving_the_end_answers_the_trade_with_both_ends_409_with_the_refusal_and_404()
    {
        Idea idea = await _bench.Idea();
        TradeResponse created = (await (await _api.Http.PostAsJsonAsync("/api/trades", new EntryRequest(idea.Id, null, null))).Content.ReadFromJsonAsync<TradeResponse>(Json))!;
        long ideaEnd = idea.Until!.Value.ToUnixTimeMilliseconds();
        DateTimeOffset later = idea.Until!.Value.AddHours(2);
        later = later.AddTicks(-(later.Ticks % TimeSpan.TicksPerSecond));
        Assert.That((created.Until, created.IdeaUntil), Is.EqualTo((ideaEnd, ideaEnd)));

        HttpResponseMessage pending = await _api.Http.PutAsJsonAsync($"/api/trades/{created.Id}/until", new MoveTradeEndRequest(later.ToUnixTimeMilliseconds()));
        await Opened(created.Id);
        HttpResponseMessage moved = await _api.Http.PutAsJsonAsync($"/api/trades/{created.Id}/until", new MoveTradeEndRequest(later.ToUnixTimeMilliseconds()));
        HttpResponseMessage near = await _api.Http.PutAsJsonAsync($"/api/trades/{created.Id}/until", new MoveTradeEndRequest(DateTimeOffset.UtcNow.AddSeconds(30).ToUnixTimeMilliseconds()));
        HttpResponseMessage unknown = await _api.Http.PutAsJsonAsync($"/api/trades/{Guid.NewGuid()}/until", new MoveTradeEndRequest(later.ToUnixTimeMilliseconds()));

        Assert.Multiple(async () =>
        {
            Assert.That((pending.StatusCode, moved.StatusCode, near.StatusCode, unknown.StatusCode), Is.EqualTo((HttpStatusCode.Conflict, HttpStatusCode.OK, HttpStatusCode.Conflict, HttpStatusCode.NotFound)));
            Assert.That((await pending.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("detail").GetString(), Is.EqualTo("Срок меняется только у открытой сделки: эта ещё ждёт входа."));
            Assert.That((await near.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("detail").GetString(), Is.EqualTo("Срок ближе минуты: закройте сделку кнопкой „Закрыть по рынку“."));
            TradeResponse answer = (await moved.Content.ReadFromJsonAsync<TradeResponse>(Json))!;
            Assert.That((answer.Until, answer.IdeaUntil, answer.State), Is.EqualTo((later.ToUnixTimeMilliseconds(), ideaEnd, "open")));
            TradeResponse listed = (await _api.Http.GetFromJsonAsync<TradePageResponse>("/api/trades?state=open", Json))!.Items.Single();
            TradeResponse one = (await _api.Http.GetFromJsonAsync<TradeResponse>($"/api/trades/{created.Id}", Json))!;
            Assert.That((listed.Until, listed.IdeaUntil), Is.EqualTo((later.ToUnixTimeMilliseconds(), ideaEnd)));
            Assert.That((one.Until, one.IdeaUntil), Is.EqualTo((later.ToUnixTimeMilliseconds(), ideaEnd)));
        });
    }

    // Change add-trade-window, task 3.3 (design.md, decision 5): one trade gives the outcome of its idea and the orders of its
    // levels as its row of the list does.
    [Test]
    public async Task One_trade_gives_the_outcome_of_its_idea_and_its_levels_as_its_row()
    {
        Idea idea = await _bench.Idea();
        TradeResponse created = (await (await _api.Http.PostAsJsonAsync("/api/trades", new EntryRequest(idea.Id, null, null))).Content.ReadFromJsonAsync<TradeResponse>(Json))!;
        DateTimeOffset at = DateTimeOffset.UtcNow;
        await _bench.Services.GetRequiredService<ITradeRepository>().ChangeAsync(created.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("e1", book.Trade.Id, TradeSide.Long, 237.40m, 0.4m, 0.05m, FillKind.Entry, null, at));
            book.Fills.Add(new TradeFill("m1", book.Trade.Id, TradeSide.Short, 239.77m, 0.2m, 0.01m, FillKind.Exit, TradeCloseReason.Milestone, at.AddSeconds(1)));
            book.Trade.Apply(book.Fills);
            book.Put(new TradeOrder(book.Trade.Id, 2, TradeOrderPurpose.Milestone, TradeCloseReason.Milestone, 0.2m, TradeOrderStatus.Filled, 1, at, "o-2", null, at, 239.77m, 1));
            book.Put(new TradeOrder(book.Trade.Id, 3, TradeOrderPurpose.Milestone, TradeCloseReason.Milestone, 0.2m, TradeOrderStatus.Sent, 1, at, "o-3", null, at, 242.15m, 2));
            book.Fills.Add(new TradeFill("x1", book.Trade.Id, TradeSide.Short, 231.38m, 0.2m, 0.01m, FillKind.Exit, TradeCloseReason.Stop, at.AddSeconds(2)));
            book.Trade.Apply(book.Fills);
            return true;
        }, ["e1", "m1", "x1"], CancellationToken.None);
        IIdeaRepository ideas = _bench.Services.GetRequiredService<IIdeaRepository>();
        Idea journal = (await ideas.FindAsync(idea.Id, CancellationToken.None))!;
        journal.State = IdeaState.Closed;
        journal.Result = -0.0213;
        await ideas.SaveAsync(journal, CancellationToken.None);

        TradeResponse row = (await _api.Http.GetFromJsonAsync<TradePageResponse>("/api/trades?state=closed", Json))!.Items.Single();
        TradeResponse one = (await _api.Http.GetFromJsonAsync<TradeResponse>($"/api/trades/{created.Id}", Json))!;

        Assert.Multiple(() =>
        {
            Assert.That(row.IdeaResult, Is.Not.Null);
            Assert.That(row.Levels, Has.Count.EqualTo(2));
            Assert.That((one.IdeaResult, one.CloseReason, one.State), Is.EqualTo((row.IdeaResult, row.CloseReason, "closed")));
            Assert.That(one.Levels, Is.EqualTo(row.Levels));
        });
    }

    // Change edit-trade-stop-and-plan, task 6.1 (design.md, decision 9), as change hand-stop-over-loss-limit, task 4.1,
    // rewrote it (design.md, decision 6): «Сохранить стоп» answers the trade with its stop set by hand as typed, 409 with the
    // refusal and 404; one trade tells the stop of its idea, the mark of the stop to send, the price of the limit now, and
    // none without a limit.
    [Test]
    public async Task Setting_the_stop_by_hand_answers_the_trade_409_and_404()
    {
        Idea idea = await _bench.Idea();
        TradeResponse created = (await (await _api.Http.PostAsJsonAsync("/api/trades", new EntryRequest(idea.Id, null, null))).Content.ReadFromJsonAsync<TradeResponse>(Json))!;

        HttpResponseMessage pending = await _api.Http.PutAsJsonAsync($"/api/trades/{created.Id}/stop", new SetTradeHandStopRequest(233.00m));
        await Opened(created.Id);
        TradeResponse before = (await _api.Http.GetFromJsonAsync<TradeResponse>($"/api/trades/{created.Id}", Json))!;
        HttpResponseMessage beyond = await _api.Http.PutAsJsonAsync($"/api/trades/{created.Id}/stop", new SetTradeHandStopRequest(228.00m));
        HttpResponseMessage unknown = await _api.Http.PutAsJsonAsync($"/api/trades/{Guid.NewGuid()}/stop", new SetTradeHandStopRequest(233.00m));
        await _bench.Services.GetRequiredService<ITradeSettingsRepository>().SaveAsync(TradeBench.Limits with { MaxLossPercent = null }, CancellationToken.None);
        TradeResponse without = (await _api.Http.GetFromJsonAsync<TradeResponse>($"/api/trades/{created.Id}", Json))!;

        Assert.Multiple(async () =>
        {
            Assert.That((pending.StatusCode, beyond.StatusCode, unknown.StatusCode), Is.EqualTo((HttpStatusCode.Conflict, HttpStatusCode.OK, HttpStatusCode.NotFound)));
            Assert.That((await pending.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("detail").GetString(), Is.EqualTo("Стоп меняется только у открытой сделки: эта ещё ждёт входа."));
            Assert.That((before.IdeaStop, before.StopMoved, before.LimitStop, before.StopRefusal), Is.EqualTo(((decimal?)231.38m, false, (decimal?)230.28m, (string?)null)));
            TradeResponse answer = (await beyond.Content.ReadFromJsonAsync<TradeResponse>(Json))!;
            Assert.That((answer.Stop, answer.StopSource, answer.IdeaStop, answer.StopMoved, answer.LimitStop),
                Is.EqualTo((228.00m, "hand", (decimal?)231.38m, true, (decimal?)230.28m)));
            Assert.That((without.LimitStop, without.StopSource), Is.EqualTo(((decimal?)null, "hand")));
        });
    }

    // Change hand-stop-over-loss-limit, task 4.1 (design.md, decision 6): «Вернуть к риску» answers the trade with its stop
    // back at the limit, 409 for a trade without a stop by hand and 404; the stop by hand is «hand» in the window and the list.
    [Test]
    public async Task Dropping_the_stop_by_hand_answers_the_trade_at_the_limit_409_and_404_and_the_list_tells_hand()
    {
        // The stop of the idea 225 is beyond the limit 3 %, 230.28: the stop of the trade is at the limit.
        Idea idea = await _bench.Idea(stop: 225);
        TradeResponse created = (await (await _api.Http.PostAsJsonAsync("/api/trades", new EntryRequest(idea.Id, null, null))).Content.ReadFromJsonAsync<TradeResponse>(Json))!;
        await Opened(created.Id);

        HttpResponseMessage notByHand = await _api.Http.DeleteAsync($"/api/trades/{created.Id}/stop");
        await _api.Http.PutAsJsonAsync($"/api/trades/{created.Id}/stop", new SetTradeHandStopRequest(228.00m));
        TradeResponse one = (await _api.Http.GetFromJsonAsync<TradeResponse>($"/api/trades/{created.Id}", Json))!;
        TradeResponse row = (await _api.Http.GetFromJsonAsync<TradePageResponse>("/api/trades?state=open", Json))!.Items.Single();
        HttpResponseMessage back = await _api.Http.DeleteAsync($"/api/trades/{created.Id}/stop");
        HttpResponseMessage unknown = await _api.Http.DeleteAsync($"/api/trades/{Guid.NewGuid()}/stop");

        Assert.Multiple(async () =>
        {
            Assert.That((notByHand.StatusCode, back.StatusCode, unknown.StatusCode), Is.EqualTo((HttpStatusCode.Conflict, HttpStatusCode.OK, HttpStatusCode.NotFound)));
            Assert.That((await notByHand.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("detail").GetString(), Is.EqualTo("У сделки нет стопа руками."));
            Assert.That((one.Stop, one.StopSource, row.Stop, row.StopSource), Is.EqualTo((228.00m, "hand", 228.00m, "hand")));
            TradeResponse answer = (await back.Content.ReadFromJsonAsync<TradeResponse>(Json))!;
            Assert.That((answer.Stop, answer.StopSource, answer.StopMoved, answer.LimitStop), Is.EqualTo((230.28m, "limit", true, (decimal?)230.28m)));
        });
    }

    // Change hand-stop-over-loss-limit, task 4.1 (design.md, decision 6): the document has «Сохранить стоп» and «Вернуть к
    // риску» on one path, the request of the stop is a price, and nothing tells whether a stop stands at the limit.
    [Test]
    public async Task The_OpenAPI_document_has_the_stop_by_hand_and_no_answer_at_the_limit()
    {
        await using WebApplicationFactory<Program> development = _api.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Development);
            builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Bench"] = BenchDatabase.ConnectionString,
                ["ExchangeAccounts:MasterKey"] = BenchTestApplication.TestMasterKey
            }));
        });
        using HttpClient http = development.CreateClient();

        string text = await http.GetStringAsync("/openapi/v1.json");
        JsonNode document = JsonNode.Parse(text)!;

        JsonObject schemas = document["components"]!["schemas"]!.AsObject();
        JsonNode stop = document["paths"]!["/api/trades/{id}/stop"]!;
        Assert.Multiple(() =>
        {
            Assert.That((string?)stop["put"]!["operationId"], Is.EqualTo("SetTradeHandStop"));
            Assert.That((string?)stop["delete"]!["operationId"], Is.EqualTo("DropTradeHandStop"));
            Assert.That(schemas["SetTradeHandStopRequest"]!["properties"]!.AsObject().Select(property => property.Key), Is.EqualTo(new[] { "stop" }));
            Assert.That(schemas.Select(schema => schema.Key), Has.None.EqualTo("TradeIdeaStopResponse").And.None.EqualTo("ChangeTradeIdeaStopRequest"));
            Assert.That(text, Does.Not.Contain("atLimit"));
        });
    }

    // Change edit-trade-stop-and-plan, task 6.1: «Сохранить план» answers the trade with its levels and the numbers of its plan,
    // and a refused plan 422 with the problem at its row.
    [Test]
    public async Task Changing_the_plan_answers_the_trade_with_its_levels_and_a_refusal_422_at_its_row()
    {
        Idea idea = await _bench.Idea();
        TradeResponse created = (await (await _api.Http.PostAsJsonAsync("/api/trades", new EntryRequest(idea.Id, null, null))).Content.ReadFromJsonAsync<TradeResponse>(Json))!;
        await Opened(created.Id);

        HttpResponseMessage changed = await _api.Http.PutAsJsonAsync($"/api/trades/{created.Id}/plan", new ChangeTradePlanRequest([new TradeLevelRequest(2m, 50m)], 3m, 1m));
        HttpResponseMessage refused = await _api.Http.PutAsJsonAsync($"/api/trades/{created.Id}/plan", new ChangeTradePlanRequest([new TradeLevelRequest(2m, 50m), new TradeLevelRequest(60m, 10m)], null, null));

        Assert.Multiple(async () =>
        {
            Assert.That((changed.StatusCode, refused.StatusCode), Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.UnprocessableEntity)));
            TradeResponse trade = (await changed.Content.ReadFromJsonAsync<TradeResponse>(Json))!;
            Assert.That(trade.Levels, Is.EqualTo(new[] { new TradeLevelResponse(1, 242.15m, 0.2m, "pending", null, 2m, 50m) }));
            Assert.That((trade.BreakevenTrigger, trade.TrailingTrigger, trade.TrailingDistance), Is.EqualTo(((decimal?)null, (decimal?)3m, (decimal?)1m)));
            JsonElement error = (await refused.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("errors")[0];
            Assert.That((error.GetProperty("field").GetString(), error.GetProperty("code").GetString()), Is.EqualTo(("levels[1]", "Range")));
        });
    }

    // Change edit-trade-stop-and-plan, task 6.1: before the move one trade tells the price of its breakeven as the trading
    // Worker counts it — from the mean price of the entry and its fee.
    [Test]
    public async Task One_trade_tells_the_price_of_its_breakeven_before_the_move()
    {
        await _bench.Services.GetRequiredService<ITradeSettingsRepository>().SaveAsync(TradeBench.Limits with { ProfitProtection = true, Profit = new ProfitPlan { BreakevenTrigger = 1m } }, CancellationToken.None);
        Idea idea = await _bench.Idea();
        TradeResponse created = (await (await _api.Http.PostAsJsonAsync("/api/trades", new EntryRequest(idea.Id, null, null))).Content.ReadFromJsonAsync<TradeResponse>(Json))!;
        await Opened(created.Id);

        TradeResponse one = (await _api.Http.GetFromJsonAsync<TradeResponse>($"/api/trades/{created.Id}", Json))!;

        decimal fee = ProfitPlanPrices.EntryFee(0.05m, 0.4m * 237.40m);
        decimal? expected = ProfitPlanPrices.Of(new ProfitPlan { BreakevenTrigger = 1m }, TradeSide.Long, 237.40m, fee, 245.54m, 0.4m, (await _bench.Bybit.RulesAsync("SOLUSDT", CancellationToken.None))!).Breakeven;
        Assert.That((one.BreakevenTrigger, one.BreakevenPrice, one.Breakeven), Is.EqualTo(((decimal?)1m, expected, false)));
        Assert.That(expected, Is.GreaterThan(237.40m));
    }

    // Change add-trade-events, task 4.3 (design.md, decision 3): the feed of a closed trade answers 200 with its events, their
    // kinds and purposes as words in lower case, and the fees and the funding under it; a trade that is not there 404.
    [Test]
    public async Task The_feed_of_a_trade_answers_its_events_and_totals_and_404_for_none()
    {
        Idea idea = await _bench.Idea();
        TradeResponse created = (await (await _api.Http.PostAsJsonAsync("/api/trades", new EntryRequest(idea.Id, null, null))).Content.ReadFromJsonAsync<TradeResponse>(Json))!;
        await Opened(created.Id);
        await _bench.Services.GetRequiredService<ITradeRepository>().ChangeAsync(created.Id, null, book =>
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            book.Fills.Add(new TradeFill("f1", book.Trade.Id, TradeSide.Long, 0m, 0m, 0.01m, FillKind.Funding, null, now.AddSeconds(1)));
            book.Fills.Add(new TradeFill("s1", book.Trade.Id, TradeSide.Short, 239.00m, 0.4m, 0.05m, FillKind.Exit, TradeCloseReason.Stop, now.AddSeconds(2)));
            book.Trade.Apply(book.Fills);
            return true;
        }, ["f1", "s1"], CancellationToken.None);

        HttpResponseMessage answer = await _api.Http.GetAsync($"/api/trades/{created.Id}/events");
        HttpResponseMessage none = await _api.Http.GetAsync($"/api/trades/{Guid.NewGuid()}/events");

        Assert.That((answer.StatusCode, none.StatusCode), Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.NotFound)));
        TradeEventsResponse feed = (await answer.Content.ReadFromJsonAsync<TradeEventsResponse>(Json))!;
        Assert.Multiple(() =>
        {
            Assert.That(feed.Events.Select(row => row.Kind), Is.EqualTo(new[] { "click", "order-written", "fill", "funding", "fill", "closed" }));
            Assert.That((feed.Events[0].Amount, feed.Events[0].Leverage, feed.Events[0].Price), Is.EqualTo(((decimal?)100m, (int?)3, (decimal?)237.40m)));
            Assert.That((feed.Events[1].Order!.Number, feed.Events[1].Order!.Purpose, feed.Events[1].Order!.Status), Is.EqualTo((1, "entry", "pending")));
            Assert.That((feed.Events[2].Fill!.Side, feed.Events[2].Fill!.Kind, feed.Events[2].Fill!.Price, feed.Events[2].Fill!.Fee, feed.Events[2].Fill!.Snapshot),
                Is.EqualTo(("long", "entry", 237.40m, 0.05m, false)));
            Assert.That((feed.Events[3].Funding, feed.Events[3].Fill), Is.EqualTo(((decimal?)-0.01m, (TradeEventFillResponse?)null)));
            Assert.That((feed.Events[4].Fill!.Kind, feed.Events[4].Fill!.Reason), Is.EqualTo(("exit", "stop")));
            Assert.That((feed.Events[5].Reason, feed.Events[5].Order, feed.Events[5].Fill), Is.EqualTo(("stop", (TradeEventOrderResponse?)null, (TradeEventFillResponse?)null)));
            Assert.That(feed.Events.Select(row => row.At), Is.Ordered);
            Assert.That((feed.Fees, feed.Funding), Is.EqualTo((0.10m, -0.01m)));
        });
        TradeResponse window = (await _api.Http.GetFromJsonAsync<TradeResponse>($"/api/trades/{created.Id}", Json))!;
        Assert.That((feed.Fees, feed.Funding), Is.EqualTo((window.Fees, window.Funding)), "the totals of the feed are the numbers of the window");
    }

    // Change add-trade-events, task 4.3: the document has the feed on its own path with its answer.
    [Test]
    public async Task The_OpenAPI_document_has_the_feed_of_a_trade()
    {
        await using WebApplicationFactory<Program> development = _api.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Development);
            builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Bench"] = BenchDatabase.ConnectionString,
                ["ExchangeAccounts:MasterKey"] = BenchTestApplication.TestMasterKey
            }));
        });
        using HttpClient http = development.CreateClient();

        JsonNode document = JsonNode.Parse(await http.GetStringAsync("/openapi/v1.json"))!;

        JsonObject schemas = document["components"]!["schemas"]!.AsObject();
        Assert.Multiple(() =>
        {
            Assert.That((string?)document["paths"]!["/api/trades/{id}/events"]!["get"]!["operationId"], Is.EqualTo("GetTradeEvents"));
            Assert.That(schemas["TradeEventsResponse"]!["properties"]!.AsObject().Select(property => property.Key), Is.EqualTo(new[] { "events", "fees", "funding" }));
            Assert.That(schemas["TradeEventResponse"]!["properties"]!.AsObject().Select(property => property.Key),
                Is.EqualTo(new[] { "at", "kind", "amount", "leverage", "price", "order", "fill", "funding", "reason" }));
        });
    }

    // Change add-manual-trades, task 5.1 (design.md, decisions 3–5): the count and the entry by hand, «Без срока», the list of a
    // pair and the trade by hand in the answers.
    [Test]
    public async Task The_count_and_the_entry_by_hand_answer_200_and_201_and_the_trade_is_manual_in_the_list()
    {
        HttpResponseMessage counted = await _api.Http.PostAsJsonAsync("/api/trades/manual/preview", new ManualEntryRequest("SOLUSDT", "long", null, 100m, 233.00m, 248.00m, null));
        HttpResponseMessage entered = await _api.Http.PostAsJsonAsync("/api/trades/manual", new ManualEntryRequest("SOLUSDT", "long", null, 100m, 233.00m, 248.00m, null));

        EntryPreviewResponse preview = (await counted.Content.ReadFromJsonAsync<EntryPreviewResponse>(Json))!;
        TradeResponse created = (await entered.Content.ReadFromJsonAsync<TradeResponse>(Json))!;
        TradeResponse listed = (await _api.Http.GetFromJsonAsync<TradePageResponse>("/api/trades?state=open&symbol=SOLUSDT", Json))!.Items.Single();
        TradePageResponse other = (await _api.Http.GetFromJsonAsync<TradePageResponse>("/api/trades?state=open&symbol=XRPUSDT", Json))!;
        Assert.Multiple(() =>
        {
            Assert.That((counted.StatusCode, entered.StatusCode), Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.Created)));
            Assert.That((preview.Side, preview.Quantity, preview.Stop, preview.StopSource, preview.Target, preview.Passed), Is.EqualTo(("long", 0.4m, (decimal?)233.00m, "idea", (decimal?)248.00m, true)));
            Assert.That((preview.IdeaEntry, preview.IdeaTarget, preview.Until), Is.EqualTo(((decimal?)null, (decimal?)null, (long?)null)));
            Assert.That(preview.Checks.Select(check => check.Code), Does.Contain("until").And.Not.Contain("idea").And.Not.Contain("time"));
            foreach (TradeResponse trade in new[] { created, listed })
            {
                Assert.That((trade.Manual, trade.IdeaId, trade.Strategy, trade.Version, trade.Timeframe), Is.EqualTo((true, (Guid?)null, (string?)null, (int?)null, (string?)null)));
                Assert.That((trade.IdeaMoment, trade.IdeaUntil, trade.Until, trade.IdeaEntry, trade.IdeaResult), Is.EqualTo(((long?)null, (long?)null, (long?)null, (decimal?)null, (double?)null)));
                Assert.That((trade.Symbol, trade.Side, trade.Stop, trade.StopSource, trade.IdeaStop), Is.EqualTo(("SOLUSDT", "long", 233.00m, "idea", (decimal?)233.00m)));
            }

            Assert.That(other.Items, Is.Empty);
        });
    }

    [Test]
    public async Task An_entry_by_hand_into_an_unknown_pair_is_404_a_wrong_side_422_and_a_refusal_422_with_its_checks()
    {
        HttpResponseMessage unknown = await _api.Http.PostAsJsonAsync("/api/trades/manual", new ManualEntryRequest("SBER", "long", null, 100m, null, null, null));
        HttpResponseMessage side = await _api.Http.PostAsJsonAsync("/api/trades/manual/preview", new ManualEntryRequest("SOLUSDT", "up", null, 100m, null, null, null));
        HttpResponseMessage refused = await _api.Http.PostAsJsonAsync("/api/trades/manual", new ManualEntryRequest("SOLUSDT", "long", null, 100m, 240.00m, null, null));

        Assert.Multiple(async () =>
        {
            Assert.That((unknown.StatusCode, side.StatusCode, refused.StatusCode), Is.EqualTo((HttpStatusCode.NotFound, HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity)));
            Assert.That((await side.Content.ReadFromJsonAsync<EntryRefusedResponse>(Json))!.Checks.Single().Code, Is.EqualTo("side"));
            Assert.That((await refused.Content.ReadFromJsonAsync<EntryRefusedResponse>(Json))!.Checks, Is.EqualTo(new[] { new EntryCheckResponse("levels", false, "Стоп лонга 240 выше цены 237.4") }));
        });
    }

    [Test]
    public async Task The_end_of_a_trade_by_hand_is_taken_away_and_an_end_with_clear_is_422()
    {
        long end = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds();
        TradeResponse created = (await (await _api.Http.PostAsJsonAsync("/api/trades/manual", new ManualEntryRequest("SOLUSDT", "long", null, 100m, null, null, end))).Content.ReadFromJsonAsync<TradeResponse>(Json))!;
        await Opened(created.Id);

        HttpResponseMessage both = await _api.Http.PutAsJsonAsync($"/api/trades/{created.Id}/until", new MoveTradeEndRequest(end, Clear: true));
        HttpResponseMessage cleared = await _api.Http.PutAsJsonAsync($"/api/trades/{created.Id}/until", new MoveTradeEndRequest(Clear: true));

        Assert.Multiple(async () =>
        {
            // The end of the entry is cut to a whole second, as a moved end is (review of add-manual-trades).
            Assert.That(created.Until, Is.EqualTo(end - end % 1000));
            Assert.That((both.StatusCode, cleared.StatusCode), Is.EqualTo((HttpStatusCode.UnprocessableEntity, HttpStatusCode.OK)));
            Assert.That((await cleared.Content.ReadFromJsonAsync<TradeResponse>(Json))!.Until, Is.Null);
        });
    }

    // Review of add-manual-trades: an end no moment can be made of is a refusal of the request, not an error of the server.
    [Test]
    public async Task An_end_out_of_the_range_of_moments_is_422_on_the_entry_by_hand_and_on_the_move_of_the_end()
    {
        const long far = 9_999_999_999_999_999;
        HttpResponseMessage counted = await _api.Http.PostAsJsonAsync("/api/trades/manual/preview", new ManualEntryRequest("SOLUSDT", "long", null, 100m, null, null, far));
        HttpResponseMessage entered = await _api.Http.PostAsJsonAsync("/api/trades/manual", new ManualEntryRequest("SOLUSDT", "long", null, 100m, null, null, far));
        HttpResponseMessage moved = await _api.Http.PutAsJsonAsync($"/api/trades/{Guid.NewGuid()}/until", new MoveTradeEndRequest(far));

        Assert.Multiple(async () =>
        {
            Assert.That((counted.StatusCode, entered.StatusCode, moved.StatusCode), Is.EqualTo((HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity)));
            Assert.That((await entered.Content.ReadFromJsonAsync<EntryRefusedResponse>(Json))!.Checks.Single().Code, Is.EqualTo("until"));
        });
    }

    [Test]
    public async Task The_OpenAPI_document_has_the_entry_by_hand_and_the_clear_of_the_end()
    {
        await using WebApplicationFactory<Program> development = _api.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Development);
            builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Bench"] = BenchDatabase.ConnectionString,
                ["ExchangeAccounts:MasterKey"] = BenchTestApplication.TestMasterKey
            }));
        });
        using HttpClient http = development.CreateClient();

        JsonNode document = JsonNode.Parse(await http.GetStringAsync("/openapi/v1.json"))!;

        JsonObject schemas = document["components"]!["schemas"]!.AsObject();
        Assert.Multiple(() =>
        {
            Assert.That((string?)document["paths"]!["/api/trades/manual"]!["post"]!["operationId"], Is.EqualTo("OpenManualTrade"));
            Assert.That((string?)document["paths"]!["/api/trades/manual/preview"]!["post"]!["operationId"], Is.EqualTo("PreviewManualEntry"));
            Assert.That(schemas["ManualEntryRequest"]!["properties"]!.AsObject().Select(property => property.Key),
                Is.EqualTo(new[] { "symbol", "side", "accountId", "amount", "stop", "target", "until" }));
            Assert.That(schemas["MoveTradeEndRequest"]!["properties"]!.AsObject().Select(property => property.Key), Does.Contain("clear"));
            Assert.That(schemas["TradeResponse"]!["properties"]!.AsObject().Select(property => property.Key), Does.Contain("manual"));
        });
    }

    private async Task Opened(Guid id)
    {
        await _bench.Services.GetRequiredService<ITradeRepository>().ChangeAsync(id, null, book =>
        {
            book.Fills.Add(new TradeFill("e1", book.Trade.Id, TradeSide.Long, 237.40m, 0.4m, 0.05m, FillKind.Entry, null, DateTimeOffset.UtcNow));
            book.Trade.Apply(book.Fills);
            return true;
        }, ["e1"], CancellationToken.None);
    }
}
