using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Dapper;

using Npgsql;

using ProfitFox.Presentation.Contracts.Errors;
using ProfitFox.Presentation.Contracts.Trades;
using ProfitFox.Tests.Integration.Application.Commands.Trades;
using ProfitFox.Tests.Integration.MarketData;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change take-moex-idea-trades, tasks 3.3 and 3.4 (design.md, decisions 9 and 17): <c>/api/risk/{exchange}</c> — the
///     set, the state and the ban of each exchange; another name is not found; the switches of the server in the state of
///     T-Invest.
/// </summary>
[NonParallelizable]
public sealed class ShareRiskControllerTests
{
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    private MarketDataServer _market = null!;
    private TradeBench _bench = null!;
    private BenchTestApplication? _api;

    [SetUp]
    public async Task Start()
    {
        _bench = await TradeBench.Start(limits: false);
        _market = await MarketDataServer.Start();
    }

    [TearDown]
    public async Task Stop()
    {
        if (_api is not null)
        {
            await _api.DisposeAsync();
        }

        await _market.DisposeAsync();
        await _bench.DisposeAsync();
    }

    // Spec trade-risk «Набор сохранён», «Комиссия вне границ», «Аккаунт другой биржи».
    [Test]
    public async Task The_set_of_T_Invest_is_saved_and_read_by_its_address_and_the_set_of_Bybit_stays()
    {
        BenchTestApplication api = Api();
        var bybit = new TradeSettingsRequest(null, 100m, 3, 200m, 5, 1000m, 3m, 50m, null, null, null);
        var shares = new TradeSettingsRequest(null, 10000m, null, 20000m, 5, 100000m, 3m, 5000m, null, null, null, FeePercent: 0.05m);
        await api.Http.PutAsJsonAsync("/api/risk/bybit/settings", bybit);

        HttpResponseMessage saved = await api.Http.PutAsJsonAsync("/api/risk/tinvest/settings", shares);
        HttpResponseMessage fee = await api.Http.PutAsJsonAsync("/api/risk/tinvest/settings", shares with { FeePercent = 3m });
        HttpResponseMessage foreign = await api.Http.PutAsJsonAsync("/api/risk/tinvest/settings", shares with { DefaultAccountId = _bench.Main.Id });

        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        TradeSettingsResponse read = (await api.Http.GetFromJsonAsync<TradeSettingsResponse>("/api/risk/tinvest/settings", Json))!;
        TradeSettingsResponse bybitRead = (await api.Http.GetFromJsonAsync<TradeSettingsResponse>("/api/risk/bybit/settings", Json))!;
        Assert.Multiple(async () =>
        {
            Assert.That((read.MaxAmount, read.MaxTotalAmount, read.MaxDayLoss, read.FeePercent, read.Leverage), Is.EqualTo(((decimal?)20000m, (decimal?)100000m, (decimal?)5000m, (decimal?)0.05m, (int?)null)));
            Assert.That((bybitRead.Leverage, bybitRead.MaxAmount, bybitRead.FeePercent), Is.EqualTo(((int?)3, (decimal?)200m, (decimal?)null)));
            Assert.That(fee.StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity));
            Assert.That((await fee.Content.ReadFromJsonAsync<ErrorResponse>(Json))!.Errors.Single().Field, Is.EqualTo("feePercent"));
            Assert.That(foreign.StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity));
            Assert.That((await foreign.Content.ReadFromJsonAsync<ErrorResponse>(Json))!.Errors.Single().Field, Is.EqualTo("defaultAccountId"));
        });
    }

    // Task 3.3: an exchange the bench does not know is not found.
    [Test]
    public async Task An_unknown_exchange_is_not_found()
    {
        BenchTestApplication api = Api();

        HttpResponseMessage state = await api.Http.GetAsync("/api/risk/binance/state");
        HttpResponseMessage settings = await api.Http.PutAsJsonAsync("/api/risk/binance/settings", new TradeSettingsRequest(null, null, null, null, null, null, null, null, null, null, null));
        HttpResponseMessage lift = await api.Http.PostAsync("/api/risk/binance/halt/lift", null);

        Assert.That((state.StatusCode, settings.StatusCode, lift.StatusCode), Is.EqualTo((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound)));
    }

    // Spec trade-risk «Свежий выкат»: both switches are off by default; the state of T-Invest says so, its currency is the
    // rouble, and its limits name the fee of the broker.
    [Test]
    public async Task After_a_fresh_rollout_the_state_of_T_Invest_says_both_switches_are_off()
    {
        BenchTestApplication api = Api();

        RiskStateResponse state = (await api.Http.GetFromJsonAsync<RiskStateResponse>("/api/risk/tinvest/state", Json))!;
        RiskStateResponse bybit = (await api.Http.GetFromJsonAsync<RiskStateResponse>("/api/risk/bybit/state", Json))!;

        Assert.Multiple(() =>
        {
            Assert.That((state.Exchange, state.Currency, state.TradingEnabled, state.ShortsEnabled), Is.EqualTo(("tinvest", "RUB", false, false)));
            Assert.That(state.Missing, Does.Contain("комиссия брокера").And.Not.Contain("плечо"));
            Assert.That((bybit.Exchange, bybit.Currency, bybit.TradingEnabled), Is.EqualTo(("bybit", "USDT", true)));
        });
    }

    // Task 3.4: the shorts switch does not act without the switch of the trading.
    [TestCase("true", "true", true, true)]
    [TestCase("true", "false", true, false)]
    [TestCase("false", "true", false, false)]
    public async Task The_switches_of_the_server_are_told_in_the_state(string enabled, string shorts, bool trading, bool shortsOn)
    {
        BenchTestApplication api = Api(enabled, shorts);

        RiskStateResponse state = (await api.Http.GetFromJsonAsync<RiskStateResponse>("/api/risk/tinvest/state", Json))!;

        Assert.That((state.TradingEnabled, state.ShortsEnabled), Is.EqualTo((trading, shortsOn)));
    }

    // Spec trade-risk «Запрет на вкладке своей биржи»: the ban of T-Invest is lifted at its address; that of Bybit stays.
    [Test]
    public async Task The_ban_of_T_Invest_is_lifted_at_its_address_and_the_ban_of_Bybit_stays()
    {
        BenchTestApplication api = Api();
        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO trade_halt (id, exchange, halted_at, loss, limit_value) VALUES (1, 'bybit', now(), 52.10, 50), (2, 'tinvest', now(), 5200, 5000)
                """);
        }

        HttpResponseMessage lifted = await api.Http.PostAsync("/api/risk/tinvest/halt/lift", null);
        RiskStateResponse shares = (await api.Http.GetFromJsonAsync<RiskStateResponse>("/api/risk/tinvest/state", Json))!;
        RiskStateResponse bybit = (await api.Http.GetFromJsonAsync<RiskStateResponse>("/api/risk/bybit/state", Json))!;

        Assert.That(lifted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((shares.Halt.HaltedAt is null, bybit.Halt.HaltedAt is null, bybit.Halt.Loss), Is.EqualTo((true, false, (decimal?)52.10m)));
    }

    // Second round of the review, finding 8: the accounts on the stream and on the poll are those of the exchange of the state.
    [Test]
    public async Task The_accounts_on_the_stream_and_the_poll_are_counted_by_the_exchange_of_the_state()
    {
        BenchTestApplication api = Api();
        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync(
                """
                INSERT INTO exchange_accounts (id, name, api_key, secret_nonce, secret_ciphertext, secret_tag, uid, created_at, exchange, broker_account)
                VALUES ('00000000-0000-0000-0000-00000000000c', 'Акции', NULL, '\x00', '\x00', '\x00', NULL, now(), 'tinvest', '2000123456');
                UPDATE exchange_accounts SET feed = 'poll', feed_changed_at = now() WHERE exchange = 'tinvest';
                UPDATE exchange_accounts SET feed = 'stream', feed_changed_at = now() WHERE exchange = 'bybit';
                """);
        }

        RiskStateResponse bybit = (await api.Http.GetFromJsonAsync<RiskStateResponse>("/api/risk/bybit/state", Json))!;
        RiskStateResponse shares = (await api.Http.GetFromJsonAsync<RiskStateResponse>("/api/risk/tinvest/state", Json))!;

        Assert.Multiple(() =>
        {
            Assert.That((bybit.Streamed, bybit.Polled.Count), Is.EqualTo((1, 0)));
            Assert.That((shares.Streamed, shares.Polled.Select(account => account.Name)), Is.EqualTo((0, new[] { "Акции" })));
            Assert.That((bybit.Accounts, shares.ExchangeAccounts, bybit.ExchangeAccounts), Is.EqualTo((2, 1, 1)), "all the accounts tell «no account at all» from «no account of Bybit»");
        });
    }

    private BenchTestApplication Api(string enabled = "false", string shorts = "false")
    {
        _api = new BenchTestApplication(_market, bybit: _bench.Bybit, settings: new Dictionary<string, string?> { ["Trading:TInvest:Enabled"] = enabled, ["Trading:TInvest:Shorts"] = shorts });
        return _api;
    }
}
