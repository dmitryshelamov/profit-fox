using ProfitFox.Application.Services.Candidates;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Graph.Enums;

namespace ProfitFox.Tests.Unit.Application.Services.Candidates;

/// <summary>
///     Change add-idea-candidate-shadow, task 1.1: the section <c>Candidates</c> is off by default with no pairs, an enabled
///     profile is checked whole, and the content of a version has one fingerprint; change use-live-book-in-candidate-pilot,
///     task 1.1: «*» in the pairs and in the fields of a combination.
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
        var settings = new CandidateSettings { Enabled = true, TakerFee = 0.055m, MaxAttemptsPerUtcDay = 0, Combos = [new CandidateComboSettings { StrategyId = Guid.NewGuid().ToString(), StrategyVersion = "1", Timeframe = "4h", Side = "up" }] };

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

    /// <summary>
    ///     Change use-live-book-in-candidate-pilot, task 1.1 (spec «Все пары и связки»): «*» alone takes every USDT perpetual of
    ///     Bybit, a field of «*» any value, and the priority is the first combination that takes the idea.
    /// </summary>
    [Test]
    public void A_star_takes_every_pair_and_every_value_of_a_field()
    {
        CandidateSettings settings = Valid();
        settings.Symbols = [" * "];
        settings.Combos =
        [
            new CandidateComboSettings { StrategyId = Strategy.ToString(), StrategyVersion = "*", Timeframe = "4h", Side = "*" },
            new CandidateComboSettings { StrategyId = "*", StrategyVersion = "*", Timeframe = "*", Side = "*" }
        ];

        CandidateProfile profile = settings.Profile();

        Assert.That(settings.Problems(), Is.Empty);
        Assert.That((profile.AllPairs, profile.Covers("PEPEUSDT"), profile.Covers("NEWLISTINGUSDT"), profile.Covers("SBER")), Is.EqualTo((true, true, true, false)));
        Assert.That(profile.Combos, Is.EqualTo(new[] { new CandidateCombo(Strategy, null, "4h", null), new CandidateCombo(null, null, null, null) }));
        Assert.That(profile.Priority(Strategy, 9, "4h", EntrySide.Short), Is.EqualTo(0), "a new version of the strategy");
        Assert.That(profile.Priority(Strategy, 1, "1h", EntrySide.Long), Is.EqualTo(1));
        Assert.That(profile.Priority(Guid.NewGuid(), 1, "15m", EntrySide.Short), Is.EqualTo(1));
    }

    [Test]
    public void A_star_beside_pairs_a_field_that_does_not_read_and_a_left_MaxBookAge_are_refused()
    {
        CandidateSettings settings = Valid();
        settings.Symbols = ["*", "BTCUSDT"];
        settings.MaxBookAge = TimeSpan.FromSeconds(3);
        settings.MaxSubscriptions = 0;
        settings.Combos = [new CandidateComboSettings { StrategyId = "strategy", StrategyVersion = "v2", Timeframe = "*", Side = "both" }];

        IReadOnlyList<string> problems = settings.Problems();

        Assert.That(problems, Has.Some.Contains("Candidates:Symbols mixes «*»"));
        Assert.That(problems, Has.Some.Contains("MaxBookAge is removed"));
        Assert.That(problems, Has.Some.Contains("MaxSubscriptions"));
        Assert.That(problems, Has.Some.Contains("«strategy»"));
        Assert.That(problems, Has.Some.Contains("«v2»"));
        Assert.That(problems, Has.Some.Contains("«both»"));
    }

    /// <summary>
    ///     Review finding 6: a timeframe is stored by the name the ideas write, so «4H» takes the ideas of 4h; one that is no
    ///     timeframe of the ideas is refused rather than never matching.
    /// </summary>
    [Test]
    public void A_timeframe_is_kept_by_the_name_of_the_ideas_and_one_that_is_none_is_refused()
    {
        CandidateSettings upper = Valid();
        upper.Combos = [new CandidateComboSettings { StrategyId = Strategy.ToString(), StrategyVersion = "3", Timeframe = " 4H ", Side = "short" }];
        CandidateSettings wrong = Valid();
        wrong.Combos = [new CandidateComboSettings { StrategyId = Strategy.ToString(), StrategyVersion = "3", Timeframe = "1m", Side = "short" }];

        Assert.That(upper.Problems(), Is.Empty);
        Assert.That(upper.Profile().Combos.Single().Timeframe, Is.EqualTo("4h"));
        Assert.That(upper.Profile().Priority(Strategy, 3, "4h", EntrySide.Short), Is.EqualTo(0));
        Assert.That(wrong.Problems(), Has.Some.Contains("timeframe «1m»"));
    }

    [Test]
    public void The_content_of_a_profile_with_stars_keeps_them_and_has_a_fingerprint_of_its_own()
    {
        CandidateSettings explicit_ = Valid();
        CandidateSettings star = Valid();
        star.Symbols = ["*"];
        star.Combos = [new CandidateComboSettings { StrategyId = Strategy.ToString(), StrategyVersion = "*", Timeframe = "4h", Side = "short" }];
        string content = CandidateProfileJson.Serialize(star.Profile());

        CandidateProfile read = CandidateProfileJson.Deserialize(content);

        Assert.That((read.Symbols, read.Combos), Is.EqualTo((new[] { "*" }, new[] { new CandidateCombo(Strategy, null, "4h", EntrySide.Short) })));
        Assert.That(CandidateProfileJson.Fingerprint(content), Is.EqualTo(CandidateProfileJson.Fingerprint(CandidateProfileJson.Serialize(read))));
        Assert.That(CandidateProfileJson.Fingerprint(content), Is.Not.EqualTo(CandidateProfileJson.Fingerprint(CandidateProfileJson.Serialize(explicit_.Profile()))));
        Assert.That(content, Does.Not.Contain("maxBookAge"));
    }

    private static readonly Guid Strategy = Guid.Parse("8f5f7c33-3c43-4b4d-8a51-5a1d0f2b8e11");

    private static CandidateSettings Valid()
    {
        return new CandidateSettings
        {
            Enabled = true,
            Version = "pilot-1",
            Symbols = ["BTCUSDT", "ethusdt"],
            Combos = [new CandidateComboSettings { StrategyId = Strategy.ToString(), StrategyVersion = "3", Timeframe = "4h", Side = "short" }]
        };
    }
}
