using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Presentation.Contracts.Errors;
using ProfitFox.Presentation.Contracts.Market;
using ProfitFox.Tests.Integration.MarketData;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change add-pump-events, task 4.1: the pump in the list of the market and in the row of a pair, the events of a pair
///     and the settings of the pump (spec pump-events «Памп в списке пар», «События пары», «Настройки пампа», «Границы
///     настроек пампа», «Новые настройки и события»).
/// </summary>
[NonParallelizable]
public sealed class MarketPumpApiTests
{
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 3, 14, 32, 5, TimeSpan.Zero);

    // The catalog of the fake service with FIGHTUSDT among the pairs.
    private static readonly string Catalog = MarketDataServer.Catalog.Replace(
        "\n]",
        """
        ,
          { "id": "fight", "listing": { "category": "Linear", "symbol": "FIGHTUSDT", "quoteAsset": "USDT", "status": "Trading", "contractType": "LinearPerpetual" }, "delistedAt": null }
        ]
        """.TrimEnd());

    private MarketDataServer _market = null!;
    private BenchTestApplication _api = null!;

    [SetUp]
    public async Task Start()
    {
        await BenchDatabase.Reset();
        _market = await MarketDataServer.Start();
        _market.Data.Catalog = Catalog;
        _api = new BenchTestApplication(_market, time: new FixedTime(Now));
    }

    [TearDown]
    public async Task Stop()
    {
        await _api.DisposeAsync();
        await _market.DisposeAsync();
    }

    // Scenario «Свежий памп»; the pump is in the answer of the pair too.
    [Test]
    public async Task A_fresh_pump_is_in_the_row_of_the_pair_with_its_moment_price_and_rise()
    {
        await Snapshot("BTCUSDT", "FIGHTUSDT");
        DateTimeOffset moment = Now.AddMinutes(-12);
        await Events(new PumpEvent("FIGHTUSDT", moment, 0.00402m, 0.34m, 2_100_000m));

        MarketPageResponse page = await Market("");
        MarketPairResponse pair = await Pair("FIGHTUSDT");

        var badge = new PumpBadgeResponse(moment.ToUnixTimeMilliseconds(), 0.00402, 0.34);
        Assert.That(page.Items.Single(row => row.Symbol == "FIGHTUSDT").Pump, Is.EqualTo(badge));
        Assert.That(page.Items.Single(row => row.Symbol == "BTCUSDT").Pump, Is.Null);
        Assert.That(pair.Pump, Is.EqualTo(badge));
    }

    // Scenario «Старше срока показа».
    [Test]
    public async Task A_pump_older_than_the_showing_is_not_in_the_row()
    {
        await Snapshot("FIGHTUSDT");
        await Events(new PumpEvent("FIGHTUSDT", Now.AddHours(-25), 0.00402m, 0.34m, 2_100_000m));

        Assert.That((await Market("")).Items.Single().Pump, Is.Null);
    }

    // Scenario «Только пампы».
    [Test]
    public async Task Only_pumps_gives_the_three_pairs_with_a_fresh_pump_and_counts_only_them()
    {
        string[] symbols = [.. Enumerable.Range(0, 516).Select(index => $"P{index:D3}USDT")];
        await Snapshot(symbols);
        await Events(
            new PumpEvent("P010USDT", Now.AddMinutes(-5), 1, 0.3m, 600_000),
            new PumpEvent("P200USDT", Now.AddHours(-2), 1, 0.3m, 600_000),
            new PumpEvent("P400USDT", Now.AddHours(-20), 1, 0.3m, 600_000),
            new PumpEvent("P500USDT", Now.AddHours(-30), 1, 0.3m, 600_000));

        MarketPageResponse page = await Market("?pumpsOnly=true");

        Assert.That(page.Total, Is.EqualTo(3));
        Assert.That(page.Items.Select(pair => pair.Symbol).Order(StringComparer.Ordinal), Is.EqualTo(new[] { "P010USDT", "P200USDT", "P400USDT" }));
    }

    // Scenarios «Сортировка по пампу» and «По возрастанию».
    [Test]
    public async Task The_sort_by_the_pump_puts_the_latest_first_or_the_earliest_first_and_the_pairs_without_one_last()
    {
        await Snapshot("AUSDT", "BUSDT", "CUSDT");
        await Events(new PumpEvent("BUSDT", Now.AddHours(-3), 1, 0.3m, 600_000), new PumpEvent("CUSDT", Now.AddMinutes(-1), 1, 0.3m, 600_000));

        MarketPageResponse down = await Market("?sort=pump");
        MarketPageResponse up = await Market("?sort=pump&direction=asc");

        Assert.That(down.Items.Select(pair => pair.Symbol), Is.EqualTo(new[] { "CUSDT", "BUSDT", "AUSDT" }));
        Assert.That(up.Items.Select(pair => pair.Symbol), Is.EqualTo(new[] { "BUSDT", "CUSDT", "AUSDT" }));
    }

    // Scenario «Два события».
    [Test]
    public async Task The_events_of_a_pair_are_the_latest_first()
    {
        var first = new PumpEvent("FIGHTUSDT", new DateTimeOffset(2026, 11, 29, 16, 0, 0, TimeSpan.Zero), 0.003m, 0.31m, 700_000m);
        var second = new PumpEvent("FIGHTUSDT", new DateTimeOffset(2026, 12, 2, 17, 0, 0, TimeSpan.Zero), 0.00402m, 0.34m, 2_100_000m);
        await Events(first, second);

        PumpEventResponse[] events = await Pumps("FIGHTUSDT");

        Assert.That(events, Is.EqualTo(new[]
        {
            new PumpEventResponse(second.Moment.ToUnixTimeMilliseconds(), 0.00402, 0.34, 2_100_000),
            new PumpEventResponse(first.Moment.ToUnixTimeMilliseconds(), 0.003, 0.31, 700_000)
        }));
    }

    // Scenarios «Событий нет» and «Пары нет».
    [Test]
    public async Task A_pair_without_events_has_an_empty_list_and_a_pair_outside_the_set_is_not_found()
    {
        Assert.That(await Pumps("BTCUSDT"), Is.Empty);

        HttpResponseMessage response = await _api.Http.GetAsync("/api/market/pairs/NOSUCHUSDT/pumps");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    // Scenario «До первого сохранения».
    [Test]
    public async Task Before_the_first_save_the_settings_are_the_defaults()
    {
        Assert.That(await Settings(), Is.EqualTo(new PumpSettingsResponse(true, 30, 6, 600_000, 72, 24)));
    }

    // Scenario «Настройки сохранены».
    [Test]
    public async Task Saved_settings_are_answered_and_read_again()
    {
        var request = new PumpSettingsRequest(true, 20, 4, 300_000, 48, 12);

        HttpResponseMessage saved = await _api.Http.PutAsJsonAsync("/api/market/pump-settings", request);

        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK), await saved.Content.ReadAsStringAsync());
        Assert.That(await saved.Content.ReadFromJsonAsync<PumpSettingsResponse>(Json), Is.EqualTo(new PumpSettingsResponse(true, 20, 4, 300_000, 48, 12)));
        Assert.That(await Settings(), Is.EqualTo(new PumpSettingsResponse(true, 20, 4, 300_000, 48, 12)));
    }

    // Scenarios «Окно больше суток» and «Два поля сразу»: 422 at the fields, the settings before stay.
    [Test]
    public async Task Settings_out_of_bounds_are_422_at_their_fields_and_change_nothing()
    {
        await _api.Http.PutAsJsonAsync("/api/market/pump-settings", new PumpSettingsRequest(true, 20, 4, 300_000, 48, 12));

        HttpResponseMessage window = await _api.Http.PutAsJsonAsync("/api/market/pump-settings", new PumpSettingsRequest(true, 20, 48, 300_000, 48, 12));
        HttpResponseMessage two = await _api.Http.PutAsJsonAsync("/api/market/pump-settings", new PumpSettingsRequest(true, 20, 4, 300_000, 0, 500));

        Assert.That(await Errors(window), Is.EqualTo(new[] { ("windowHours", "целое от 1 до 24 часов") }));
        Assert.That((await Errors(two)).Select(error => error.Field), Is.EqualTo(new[] { "pauseHours", "shownHours" }));
        Assert.That(await Settings(), Is.EqualTo(new PumpSettingsResponse(true, 20, 4, 300_000, 48, 12)));
    }

    // Scenario «Срок показа сократили».
    [Test]
    public async Task A_shorter_showing_hides_the_pump_from_the_row_and_keeps_the_event_of_the_pair()
    {
        await Snapshot("FIGHTUSDT");
        await Events(new PumpEvent("FIGHTUSDT", Now.AddHours(-7), 0.00402m, 0.34m, 2_100_000m));
        Assert.That((await Market("")).Items.Single().Pump, Is.Not.Null, "shown for 24 hours");

        await _api.Http.PutAsJsonAsync("/api/market/pump-settings", new PumpSettingsRequest(true, 30, 6, 600_000, 72, 6));

        Assert.That((await Market("")).Items.Single().Pump, Is.Null);
        Assert.That(await Pumps("FIGHTUSDT"), Has.Length.EqualTo(1));
    }

    // Scenarios «Старое событие цело» and «Детектор выключен»: a higher threshold and a detector switched off leave the event
    // and its column.
    [Test]
    public async Task A_higher_rise_and_a_detector_switched_off_leave_the_event_in_the_column()
    {
        await Snapshot("FIGHTUSDT");
        await Events(new PumpEvent("FIGHTUSDT", Now.AddHours(-1), 0.00402m, 0.34m, 2_100_000m));

        await _api.Http.PutAsJsonAsync("/api/market/pump-settings", new PumpSettingsRequest(true, 50, 6, 600_000, 72, 24));
        double? risen = (await Market("")).Items.Single().Pump?.Rise;
        await _api.Http.PutAsJsonAsync("/api/market/pump-settings", new PumpSettingsRequest(false, 30, 6, 600_000, 72, 24));
        double? off = (await Market("")).Items.Single().Pump?.Rise;

        Assert.That((risen, off), Is.EqualTo(((double?)0.34, (double?)0.34)));
    }

    private static Task Snapshot(params string[] symbols)
    {
        return BenchServices.Get<IMarketPairRepository>().ReplaceAsync(
            [.. symbols.Select((symbol, index) => new MarketPair(symbol, 1, 0, 0, 0, 1_000_000 - index, 1000, 100_000, 0.0001m, null, Now, InstrumentKind.Crypto))],
            CancellationToken.None);
    }

    private static Task Events(params PumpEvent[] events)
    {
        return BenchServices.Get<IPumpEventRepository>().AddAsync(events, CancellationToken.None);
    }

    private async Task<MarketPageResponse> Market(string query)
    {
        HttpResponseMessage response = await _api.Http.GetAsync($"/api/market/pairs{query}");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<MarketPageResponse>(Json))!;
    }

    private async Task<MarketPairResponse> Pair(string symbol)
    {
        HttpResponseMessage response = await _api.Http.GetAsync($"/api/market/pairs/{symbol}");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<MarketPairResponse>(Json))!;
    }

    private async Task<PumpEventResponse[]> Pumps(string symbol)
    {
        HttpResponseMessage response = await _api.Http.GetAsync($"/api/market/pairs/{symbol}/pumps");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PumpEventResponse[]>(Json))!;
    }

    private async Task<PumpSettingsResponse> Settings()
    {
        HttpResponseMessage response = await _api.Http.GetAsync("/api/market/pump-settings");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PumpSettingsResponse>(Json))!;
    }

    private static async Task<(string? Field, string Reason)[]> Errors(HttpResponseMessage response)
    {
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity), await response.Content.ReadAsStringAsync());
        return [.. (await response.Content.ReadFromJsonAsync<ErrorResponse>(Json))!.Errors.Select(error => (error.Field, error.Reason))];
    }
}