using System.Net;
using System.Net.Http.Json;

using Microsoft.Extensions.DependencyInjection;

using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Presentation.Contracts.Trades;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change add-to-trade, task 5.1 (design.md, decision 9): the count of an add and the add to an open long of 0.4
///     <c>SOLUSDT</c> entered at 237.40, at the price 240.00 — 200 with the count and the window, 404, 409 with the checks that
///     did not pass — and the amount of the trade with its adds in the window and the list.
/// </summary>
public sealed partial class TradesControllerTests
{
    [Test]
    public async Task The_count_of_an_add_gives_the_numbers_and_every_check()
    {
        TradeResponse trade = await OpenedForAdd();

        HttpResponseMessage answer = await _api.Http.PostAsJsonAsync($"/api/trades/{trade.Id}/add/preview", new AddRequest(96m));
        AddPreviewResponse preview = (await answer.Content.ReadFromJsonAsync<AddPreviewResponse>(Json))!;

        Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(preview.Passed, Is.True, string.Join("; ", preview.Checks.Where(check => !check.Passed).Select(check => check.Text)));
        Assert.That((preview.Side, preview.Price, preview.Quantity, preview.AmountBefore, preview.AmountAfter, preview.HeldAfter), Is.EqualTo(("long", 240m, 0.4m, 100m, 196m, 0.8m)));
        Assert.That((preview.AverageAfter, preview.StopSourceBefore, preview.Free), Is.EqualTo(((decimal?)238.70m, "idea", (decimal?)1250.40m)));
    }

    // Spec idea-trades «Проверка не прошла»: the count is given whole, the check of the amount of a trade not passed.
    [Test]
    public async Task The_count_of_an_add_over_the_limit_of_a_trade_is_given_whole_with_the_check_not_passed()
    {
        TradeResponse trade = await OpenedForAdd();

        AddPreviewResponse preview = (await (await _api.Http.PostAsJsonAsync($"/api/trades/{trade.Id}/add/preview", new AddRequest(150m))).Content.ReadFromJsonAsync<AddPreviewResponse>(Json))!;

        Assert.That(preview.Passed, Is.False);
        Assert.That(preview.Checks.Where(check => !check.Passed).Select(check => check.Code), Is.EqualTo(new[] { "amount" }));
        Assert.That(preview.AmountAfter, Is.EqualTo(250m));
    }

    [Test]
    public async Task An_add_answers_the_window_with_the_amount_and_the_add_waiting_and_a_second_one_is_409()
    {
        TradeResponse trade = await OpenedForAdd();

        HttpResponseMessage added = await _api.Http.PostAsJsonAsync($"/api/trades/{trade.Id}/add", new AddRequest(96m));
        TradeResponse window = (await added.Content.ReadFromJsonAsync<TradeResponse>(Json))!;
        HttpResponseMessage second = await _api.Http.PostAsJsonAsync($"/api/trades/{trade.Id}/add", new AddRequest(10m));
        EntryRefusedResponse refused = (await second.Content.ReadFromJsonAsync<EntryRefusedResponse>(Json))!;
        TradePageResponse list = (await _api.Http.GetFromJsonAsync<TradePageResponse>("/api/trades?state=open", Json))!;

        Assert.That(added.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((window.Amount, window.TotalAmount), Is.EqualTo((100m, 196m)));
        Assert.That(window.Adds.Select(add => (add.Amount, add.Quantity, add.Price, add.State, add.Reason)), Is.EqualTo(new[] { (96m, 0.4m, (decimal?)null, "pending", (string?)null) }));
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(refused.Checks.Select(check => check.Text), Does.Contain("Прошлая добавка ещё не исполнилась"));
        Assert.That(list.Items.Single().TotalAmount, Is.EqualTo(196m));
    }

    [Test]
    public async Task An_add_to_a_trade_that_is_not_there_is_404()
    {
        Assert.That((await _api.Http.PostAsJsonAsync($"/api/trades/{Guid.NewGuid()}/add/preview", new AddRequest(96m))).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await _api.Http.PostAsJsonAsync($"/api/trades/{Guid.NewGuid()}/add", new AddRequest(96m))).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    // The window of a trade with an add filled gives the mean price of its fills; a trade without adds has none.
    [Test]
    public async Task The_window_gives_an_add_filled_with_the_price_of_its_fills()
    {
        TradeResponse trade = await OpenedForAdd();
        TradeResponse plain = (await _api.Http.GetFromJsonAsync<TradeResponse>($"/api/trades/{trade.Id}", Json))!;
        await _api.Http.PostAsJsonAsync($"/api/trades/{trade.Id}/add", new AddRequest(96m));
        await Trades.ChangeAsync(trade.Id, null, book =>
        {
            TradeOrder add = book.Orders.Single(order => order.Purpose == TradeOrderPurpose.Add);
            book.Put(add with { Status = TradeOrderStatus.Filled, Filled = 0.4m, Price = 240.10m });
            return true;
        }, null, CancellationToken.None);

        TradeResponse window = (await _api.Http.GetFromJsonAsync<TradeResponse>($"/api/trades/{trade.Id}", Json))!;

        Assert.That((plain.TotalAmount, plain.Adds), Is.EqualTo((100m, Array.Empty<TradeAddResponse>())));
        Assert.That(window.Adds.Single(), Is.EqualTo(window.Adds.Single() with { Amount = 96m, Price = 240.10m, State = "filled" }));
    }

    private ITradeRepository Trades => _bench.Services.GetRequiredService<ITradeRepository>();

    // An open long of 0.4 SOLUSDT for 100 USDT entered at 237.40; the price is 240.00.
    private async Task<TradeResponse> OpenedForAdd()
    {
        Domain.Entities.Ideas.Idea idea = await _bench.Idea();
        TradeResponse created = (await (await _api.Http.PostAsJsonAsync("/api/trades", new EntryRequest(idea.Id, null, null))).Content.ReadFromJsonAsync<TradeResponse>(Json))!;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await Trades.ChangeAsync(created.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("e1", book.Trade.Id, TradeSide.Long, 237.40m, 0.4m, 0.05m, FillKind.Entry, null, now));
            book.Trade.Apply(book.Fills);
            book.Put(book.Orders.Single(order => order.Purpose == TradeOrderPurpose.Entry) with { Status = TradeOrderStatus.Filled });
            return true;
        }, ["e1"], CancellationToken.None);
        _bench.Bybit.Price("SOLUSDT", 240m);
        return created;
    }
}
