using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Tests.Unit.Domain.ValueObjects.Market;

/// <summary>
///     Change add-pump-events, task 1.1: the defaults of the settings of the pump (spec pump-events «Настройки пампа» — «До
///     первого сохранения») and their bounds (spec «Границы настроек пампа»).
/// </summary>
public sealed class PumpSettingsTests
{
    [Test]
    public void The_defaults_are_on_30_percent_6_hours_600_000_USDT_72_hours_and_24_hours_and_pass()
    {
        PumpSettings settings = PumpSettings.Default;

        Assert.Multiple(() =>
        {
            Assert.That(settings.Enabled, Is.True);
            Assert.That(settings.RisePercent, Is.EqualTo(30m));
            Assert.That(settings.WindowHours, Is.EqualTo(6));
            Assert.That(settings.TurnoverUsdt, Is.EqualTo(600_000L));
            Assert.That(settings.PauseHours, Is.EqualTo(72));
            Assert.That(settings.ShownHours, Is.EqualTo(24));
            Assert.That(settings.Check(), Is.Empty);
        });
    }

    // Spec «Окно больше суток».
    [Test]
    public void A_window_of_48_hours_is_refused_at_the_window()
    {
        IReadOnlyList<SettingsProblem> problems = (PumpSettings.Default with { WindowHours = 48 }).Check();

        Assert.That(problems.Select(problem => (problem.Field, problem.Reason)), Is.EqualTo(new[] { ("windowHours", "целое от 1 до 24 часов") }));
    }

    // Spec «Рост меньше границы».
    [Test]
    public void A_rise_of_2_percent_is_refused_at_the_rise()
    {
        IReadOnlyList<SettingsProblem> problems = (PumpSettings.Default with { RisePercent = 2m }).Check();

        Assert.That(problems.Select(problem => problem.Field), Is.EqualTo(new[] { "risePercent" }));
        Assert.That(problems[0].Reason, Does.Contain("от 5 до 1000 %"));
    }

    // Spec «Два поля сразу».
    [Test]
    public void A_pause_of_0_and_a_showing_of_500_hours_are_both_refused()
    {
        IReadOnlyList<SettingsProblem> problems = (PumpSettings.Default with { PauseHours = 0, ShownHours = 500 }).Check();

        Assert.That(problems.Select(problem => problem.Field), Is.EqualTo(new[] { "pauseHours", "shownHours" }));
    }

    [TestCase(4.9, false)]
    [TestCase(5, true)]
    [TestCase(30.5, true)]
    [TestCase(30.25, false)]
    [TestCase(1000, true)]
    [TestCase(1000.1, false)]
    public void The_rise_is_from_5_to_1000_with_one_digit_after_the_point(decimal rise, bool passes)
    {
        Assert.That((PumpSettings.Default with { RisePercent = rise }).Check().Any(problem => problem.Field == "risePercent"), Is.EqualTo(!passes));
    }

    [TestCase(0, false)]
    [TestCase(1, true)]
    [TestCase(24, true)]
    [TestCase(25, false)]
    public void The_window_is_from_1_to_24_hours(int hours, bool passes)
    {
        Assert.That((PumpSettings.Default with { WindowHours = hours }).Check().Any(problem => problem.Field == "windowHours"), Is.EqualTo(!passes));
    }

    [TestCase(-1L, false)]
    [TestCase(0L, true)]
    [TestCase(1_000_000_000L, true)]
    [TestCase(1_000_000_001L, false)]
    public void The_turnover_is_from_0_to_a_billion(long turnover, bool passes)
    {
        Assert.That((PumpSettings.Default with { TurnoverUsdt = turnover }).Check().Any(problem => problem.Field == "turnoverUsdt"), Is.EqualTo(!passes));
    }

    [TestCase(0, false)]
    [TestCase(1, true)]
    [TestCase(720, true)]
    [TestCase(721, false)]
    public void The_pause_is_from_1_to_720_hours(int hours, bool passes)
    {
        Assert.That((PumpSettings.Default with { PauseHours = hours }).Check().Any(problem => problem.Field == "pauseHours"), Is.EqualTo(!passes));
    }

    [TestCase(0, false)]
    [TestCase(1, true)]
    [TestCase(168, true)]
    [TestCase(169, false)]
    public void The_showing_is_from_1_to_168_hours(int hours, bool passes)
    {
        Assert.That((PumpSettings.Default with { ShownHours = hours }).Check().Any(problem => problem.Field == "shownHours"), Is.EqualTo(!passes));
    }
}
