using Dapper;

using Npgsql;

using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.Dapper.Repositories.Trades;

/// <summary>
///     Change take-idea-trades, task 2.2: the settings of the risk module in <c>trade_settings</c> (spec trade-risk «Настройки
///     сохранены», «Значения по умолчанию»).
/// </summary>
[NonParallelizable]
public sealed class TradeSettingsRepositoryTests
{
    private ITradeSettingsRepository _settings = null!;

    [SetUp]
    public async Task Empty()
    {
        await BenchDatabase.Reset();
        _settings = BenchServices.Get<ITradeSettingsRepository>();
    }

    [Test]
    public async Task Before_the_first_save_there_are_no_limits_and_the_default_times_and_attempts()
    {
        Assert.That(await _settings.GetAsync(CancellationToken.None), Is.EqualTo(TradeSettings.Empty));
    }

    // Spec «Настройки сохранены».
    [Test]
    public async Task Saved_settings_read_back_as_they_were()
    {
        ExchangeAccount account = await TradeStore.Account();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var saved = new TradeSettings
        {
            DefaultAccountId = account.Id,
            DefaultAmount = 100m,
            Leverage = 3,
            MaxAmount = 200m,
            MaxOpenTrades = 5,
            MaxTotalAmount = 1000m,
            MaxLossPercent = 3m,
            MaxDayLoss = 50m,
            ExpiryMargin = TimeSpan.FromMinutes(5),
            EntryWait = TimeSpan.FromSeconds(45),
            StopAttempts = 4,
            SavedAt = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond))
        };

        await _settings.SaveAsync(saved, CancellationToken.None);
        await _settings.SaveAsync(saved, CancellationToken.None);

        Assert.That(await _settings.GetAsync(CancellationToken.None), Is.EqualTo(saved));
    }

    [Test]
    public async Task The_default_account_removed_leaves_the_setting_empty()
    {
        ExchangeAccount account = await TradeStore.Account();
        await _settings.SaveAsync(new TradeSettings { DefaultAccountId = account.Id, SavedAt = DateTimeOffset.UtcNow }, CancellationToken.None);

        await BenchServices.Get<IExchangeAccountRepository>().DeleteAsync(account.Id, CancellationToken.None);

        Assert.That((await _settings.GetAsync(CancellationToken.None)).DefaultAccountId, Is.Null);
    }
    // Change add-profit-protection, task 2.2: spec trade-profit-protection «Параметры сохранены».
    [Test]
    public async Task The_switch_and_the_plan_read_back_as_they_were_saved()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var saved = new TradeSettings
        {
            Leverage = 3,
            ProfitProtection = true,
            Profit = new ProfitPlan { BreakevenTrigger = 0.3m, Levels = [new ProfitLevel(1m, 50m), new ProfitLevel(2.5m, 25m)], TrailingTrigger = 1m, TrailingDistance = 0.5m },
            SavedAt = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond))
        };

        await _settings.SaveAsync(saved, CancellationToken.None);

        Assert.That(await _settings.GetAsync(CancellationToken.None), Is.EqualTo(saved));
    }

    // Spec «Свежий стенд»: the switch is off.
    [Test]
    public async Task On_a_fresh_bench_the_protection_is_off_and_without_a_plan()
    {
        TradeSettings read = await _settings.GetAsync(CancellationToken.None);
        Assert.That((read.ProfitProtection, read.Profit), Is.EqualTo((false, ProfitPlan.None)));
    }

    // Spec «Параметры переживают выключение».
    [Test]
    public async Task The_plan_saved_with_the_switch_off_is_the_same_when_it_is_on_again()
    {
        var plan = new ProfitPlan { BreakevenTrigger = 0.3m, Levels = [new ProfitLevel(1m, 50m)] };
        await _settings.SaveAsync(new TradeSettings { ProfitProtection = true, Profit = plan, SavedAt = DateTimeOffset.UtcNow }, CancellationToken.None);
        await _settings.SaveAsync((await _settings.GetAsync(CancellationToken.None)) with { ProfitProtection = false }, CancellationToken.None);
        await _settings.SaveAsync((await _settings.GetAsync(CancellationToken.None)) with { ProfitProtection = true }, CancellationToken.None);

        TradeSettings read = await _settings.GetAsync(CancellationToken.None);
        Assert.That((read.ProfitProtection, read.Profit), Is.EqualTo((true, plan)));
    }

    // A row saved before the migration has none of the new columns set: an empty plan, the switch off.
    [Test]
    public async Task A_row_saved_before_the_migration_reads_without_a_plan_and_with_the_switch_off()
    {
        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            await connection.ExecuteAsync("INSERT INTO trade_settings (id, leverage, max_amount, saved_at) VALUES (1, 3, 200, now())");
        }

        TradeSettings read = await _settings.GetAsync(CancellationToken.None);
        Assert.That((read.Leverage, read.ProfitProtection, read.Profit), Is.EqualTo(((int?)3, false, ProfitPlan.None)));
    }
}
