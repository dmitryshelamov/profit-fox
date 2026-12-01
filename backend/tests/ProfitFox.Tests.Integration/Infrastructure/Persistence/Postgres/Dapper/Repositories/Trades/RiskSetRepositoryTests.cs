using Dapper;

using Npgsql;

using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Trades;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.Dapper.Repositories.Trades;

/// <summary>
///     Change take-moex-idea-trades, task 3.1 (design.md, decision 9): the settings of the risk are a set per exchange; the
///     row of before is the set of Bybit.
/// </summary>
[NonParallelizable]
public sealed class RiskSetRepositoryTests
{
    private ITradeSettingsRepository _settings = null!;

    [SetUp]
    public async Task Empty()
    {
        await BenchDatabase.Reset();
        _settings = BenchServices.Get<ITradeSettingsRepository>();
    }

    // Spec trade-risk «Набор сохранён».
    [Test]
    public async Task The_set_of_T_Invest_is_kept_and_the_set_of_Bybit_does_not_change()
    {
        var bybit = new TradeSettings { Leverage = 3, MaxAmount = 200m, MaxOpenTrades = 5, MaxTotalAmount = 1000m, MaxLossPercent = 3m, MaxDayLoss = 50m, SavedAt = Now() };
        var shares = new TradeSettings { MaxAmount = 20000m, MaxOpenTrades = 5, MaxTotalAmount = 100000m, MaxLossPercent = 3m, MaxDayLoss = 5000m, FeePercent = 0.05m, SavedAt = Now() };
        await _settings.SaveAsync(MarketExchange.Bybit, bybit, CancellationToken.None);

        await _settings.SaveAsync(MarketExchange.TInvest, shares, CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(await _settings.GetAsync(MarketExchange.TInvest, CancellationToken.None), Is.EqualTo(shares));
            Assert.That(await _settings.GetAsync(MarketExchange.Bybit, CancellationToken.None), Is.EqualTo(bybit));
        });
    }

    // Spec trade-risk «Прежние настройки — набор Bybit».
    [Test]
    public async Task The_settings_saved_before_the_sets_are_the_set_of_Bybit_and_the_set_of_T_Invest_is_empty()
    {
        await using (NpgsqlConnection connection = await BenchServices.Get<NpgsqlDataSource>().OpenConnectionAsync())
        {
            // The one row of before: id 1, the exchange of its default.
            await connection.ExecuteAsync(
                """
                INSERT INTO trade_settings (id, leverage, max_amount, max_open_trades, max_total_amount, max_loss_percent, max_day_loss, saved_at)
                VALUES (1, 3, 200, 5, 1000, 3, 50, now())
                """);
        }

        TradeSettings bybit = await _settings.GetAsync(MarketExchange.Bybit, CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That((bybit.Leverage, bybit.MaxAmount, bybit.MaxOpenTrades, bybit.MaxTotalAmount, bybit.MaxLossPercent, bybit.MaxDayLoss), Is.EqualTo((3, 200m, 5, 1000m, 3m, 50m)));
            Assert.That(await _settings.GetAsync(MarketExchange.TInvest, CancellationToken.None), Is.EqualTo(TradeSettings.Empty));
        });
    }

    private static DateTimeOffset Now()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }
}
