using ProfitFox.Application.Services.Candidates;
using ProfitFox.Domain.ValueObjects.Candidates;

namespace ProfitFox.Tests.Unit.Application.Services.Candidates;

/// <summary>
///     Change add-idea-candidate-shadow, task 1.1: the section <c>Candidates</c> is off by default with no pairs, an enabled
///     profile is checked whole, and the content of a version has one fingerprint.
/// </summary>
public sealed class CandidateSettingsTests
{
    [Test]
    public void The_pilot_is_off_by_default_with_nothing_to_check()
    {
        var settings = new CandidateSettings();
        var pilot = new CandidatePilot(settings);

        Assert.That((settings.Enabled, settings.Symbols, settings.Combos, settings.MaxAttemptsPerUtcDay), Is.EqualTo((false, new List<string>(), new List<CandidateComboSettings>(), 5)));
        Assert.That(settings.Problems(), Is.Empty);
        Assert.That((pilot.Enabled, pilot.Profile), Is.EqualTo((false, (CandidateProfile?)null)));
    }

    [Test]
    public void An_enabled_pilot_needs_a_version_pairs_combinations_and_sane_limits()
    {
        var settings = new CandidateSettings { Enabled = true, TakerFee = 0.055m, MaxAttemptsPerUtcDay = 0, Combos = [new CandidateComboSettings { StrategyId = Guid.NewGuid(), StrategyVersion = 1, Timeframe = "4h", Side = "up" }] };

        IReadOnlyList<string> problems = settings.Problems();

        Assert.That(problems, Has.Some.Contains("Version"));
        Assert.That(problems, Has.Some.Contains("Symbols"));
        Assert.That(problems, Has.Some.Contains("TakerFee"));
        Assert.That(problems, Has.Some.Contains("MaxAttemptsPerUtcDay"));
        Assert.That(problems, Has.Some.Contains("«up»"));
    }

    [Test]
    public void A_valid_profile_passes_and_its_content_has_one_fingerprint()
    {
        CandidateSettings settings = Valid();
        string content = CandidateProfileJson.Serialize(settings.Profile());

        Assert.That(settings.Problems(), Is.Empty);
        Assert.That(CandidateProfileJson.Fingerprint(CandidateProfileJson.Serialize(Valid().Profile())), Is.EqualTo(CandidateProfileJson.Fingerprint(content)));
        settings.MaxSpreadBps = 11;
        Assert.That(CandidateProfileJson.Fingerprint(CandidateProfileJson.Serialize(settings.Profile())), Is.Not.EqualTo(CandidateProfileJson.Fingerprint(content)));
        CandidateProfile read = CandidateProfileJson.Deserialize(content);
        Assert.That((read.Version, read.Symbols, read.Combos, read.MaxSpreadBps), Is.EqualTo((Valid().Version, Valid().Profile().Symbols, Valid().Profile().Combos, 10m)));
    }

    private static readonly Guid Strategy = Guid.Parse("8f5f7c33-3c43-4b4d-8a51-5a1d0f2b8e11");

    private static CandidateSettings Valid()
    {
        return new CandidateSettings
        {
            Enabled = true,
            Version = "pilot-1",
            Symbols = ["BTCUSDT", "ethusdt"],
            Combos = [new CandidateComboSettings { StrategyId = Strategy, StrategyVersion = 3, Timeframe = "4h", Side = "short" }]
        };
    }
}
