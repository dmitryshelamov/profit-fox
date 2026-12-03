using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Market;

namespace ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.Dapper.Repositories.Market;

/// <summary>
///     Change add-pump-events, task 2.2: the settings of the pump in the one row of <c>pump_settings</c> (spec pump-events
///     «Настройки пампа» — «До первого сохранения», «Настройки сохранены»).
/// </summary>
[NonParallelizable]
public sealed class PumpSettingsRepositoryTests
{
    private static readonly DateTimeOffset Moment = new DateTimeOffset(2026, 12, 3, 16, 42, 0, TimeSpan.Zero);
    private IPumpSettingsRepository _settings = null!;

    [SetUp]
    public async Task Empty()
    {
        await BenchDatabase.Reset();
        _settings = BenchServices.Get<IPumpSettingsRepository>();
    }

    // Spec «До первого сохранения».
    [Test]
    public async Task Before_the_first_save_the_settings_are_the_defaults()
    {
        Assert.That(await _settings.GetAsync(CancellationToken.None), Is.EqualTo(PumpSettings.Default));
    }

    // Spec «Настройки сохранены».
    [Test]
    public async Task Saved_settings_read_back_as_they_were()
    {
        var saved = new PumpSettings { Enabled = true, RisePercent = 20m, WindowHours = 4, TurnoverUsdt = 300_000, PauseHours = 48, ShownHours = 12, SavedAt = Moment };

        await _settings.SaveAsync(saved, CancellationToken.None);

        Assert.That(await _settings.GetAsync(CancellationToken.None), Is.EqualTo(saved));
    }

    [Test]
    public async Task A_second_save_replaces_the_first()
    {
        await _settings.SaveAsync(new PumpSettings { RisePercent = 20m, WindowHours = 4, TurnoverUsdt = 300_000, PauseHours = 48, ShownHours = 12, SavedAt = Moment }, CancellationToken.None);
        var second = new PumpSettings { Enabled = false, RisePercent = 12.5m, WindowHours = 24, TurnoverUsdt = 0, PauseHours = 720, ShownHours = 168, SavedAt = Moment.AddHours(1) };

        await _settings.SaveAsync(second, CancellationToken.None);

        Assert.That(await _settings.GetAsync(CancellationToken.None), Is.EqualTo(second));
    }

    // Review of add-pump-events, task 9.2: the moment of the save is kept with the settings; a save without one takes the
    // clock of the database.
    [Test]
    public async Task A_save_without_a_moment_is_dated_by_the_database()
    {
        DateTimeOffset before = DateTimeOffset.UtcNow.AddMinutes(-1);

        await _settings.SaveAsync(new PumpSettings { RisePercent = 20m }, CancellationToken.None);

        Assert.That((await _settings.GetAsync(CancellationToken.None)).SavedAt, Is.InRange(before, DateTimeOffset.UtcNow.AddMinutes(1)));
    }
}