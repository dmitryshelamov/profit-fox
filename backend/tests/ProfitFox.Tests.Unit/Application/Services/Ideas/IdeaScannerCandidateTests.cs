using ProfitFox.Application.Services.Candidates;
using ProfitFox.Domain.Entities.Candidates;
using ProfitFox.Domain.Entities.Candidates.Enums;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Lists;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

using static ProfitFox.Tests.Unit.Application.Services.Ideas.ScannerRig;

namespace ProfitFox.Tests.Unit.Application.Services.Ideas;

/// <summary>
///     Change add-idea-candidate-shadow, task 1.3: the scanner brings an event of the pilot only with the first insert of a
///     fresh idea of a pair and a combination of the pilot on the live feed; an idea of a catch-up, an old idea, another pair
///     and a disabled pilot bring none.
/// </summary>
public sealed class IdeaScannerCandidateTests
{
    private static readonly DateTimeOffset Eleven = Ten.AddHours(1);

    [Test]
    public async Task A_fresh_idea_of_the_pilot_on_the_live_feed_brings_one_event()
    {
        (ScannerRig rig, _) = await Rig(enabled: true);

        await rig.Minutes("BTCUSDT", Ten, 60, close: 101);
        await rig.Minutes("ETHUSDT", Ten, 60, close: 101);
        await rig.At(Eleven.AddSeconds(15));

        Assert.That(rig.Ideas.Ideas, Has.Count.EqualTo(2));
        Assert.That(rig.Ideas.Intakes.Select(item => (item.Idea.Symbol, item.Intake.ProfileVersion, item.Intake.AvailableAt, item.Intake.Priority)), Is.EqualTo(new[]
        {
            ("BTCUSDT", "pilot-1", Eleven.AddSeconds(15), 0)
        }), "ETHUSDT is not a pair of the pilot");
    }

    [Test]
    public async Task A_disabled_pilot_brings_no_event()
    {
        (ScannerRig rig, _) = await Rig(enabled: false);

        await rig.Minutes("BTCUSDT", Ten, 60, close: 101);
        await rig.At(Eleven.AddSeconds(15));

        Assert.That((rig.Ideas.Ideas.Count, rig.Ideas.Intakes.Count), Is.EqualTo((1, 0)));
    }

    [Test]
    public async Task An_idea_older_than_the_limit_brings_no_event()
    {
        (ScannerRig rig, _) = await Rig(enabled: true, age: TimeSpan.FromSeconds(10));

        await rig.Minutes("BTCUSDT", Ten, 60, close: 101);
        await rig.At(Eleven.AddSeconds(15));

        Assert.That((rig.Ideas.Ideas.Count, rig.Ideas.Intakes.Count), Is.EqualTo((1, 0)), "written 15 s after its close, over the limit of 10 s");
    }

    [Test]
    public async Task An_idea_of_a_catch_up_brings_no_event()
    {
        (ScannerRig rig, _) = await Rig(enabled: true, quietStart: false);

        // The feed catches up: the minutes run past the close before the scanner ever saw it quiet.
        await rig.Minutes("BTCUSDT", Ten, 62, close: 101);
        await rig.At(Eleven.AddSeconds(15), quiet: false);

        Assert.That(rig.Ideas.Ideas, Is.Not.Empty);
        Assert.That(rig.Ideas.Intakes, Is.Empty);
    }

    /// <summary>
    ///     An idea of a share of T-Invest is never of the pilot, even under a ticker of its pairs.
    /// </summary>
    [Test]
    public async Task An_idea_of_another_exchange_brings_no_event()
    {
        var strategy = Guid.NewGuid();
        var pilot = new CandidatePilot(Settings(strategy, TimeSpan.FromMinutes(2)));
        await pilot.RegisterAsync(new ProfileStore(), null, CancellationToken.None);

        Assert.That(pilot.Intake(Idea(strategy, Exchange.Bybit), live: true, Eleven.AddSeconds(5)), Is.Not.Null);
        Assert.That(pilot.Intake(Idea(strategy, Exchange.TInvest), live: true, Eleven.AddSeconds(5)), Is.Null);
    }

    private static Idea Idea(Guid strategy, Exchange exchange)
    {
        return new Idea
        {
            Id = Guid.NewGuid(), StrategyId = strategy, StrategyName = "close-up", StrategyVersion = 4, Timeframe = TimeSpan.FromHours(1),
            Symbol = "BTCUSDT", Side = ProfitFox.Domain.ValueObjects.Graph.Enums.EntrySide.Long, Moment = Eleven, Size = 100, After = TimeSpan.FromHours(8),
            CandleClose = 101, Exchange = exchange
        };
    }

    [Test]
    public async Task A_version_kept_with_another_content_leaves_the_pilot_off()
    {
        var store = new ProfileStore();
        store.Kept["pilot-1"] = "another";
        var pilot = new CandidatePilot(Settings(Guid.NewGuid(), TimeSpan.FromMinutes(2)));

        Assert.That(await pilot.RegisterAsync(store, null, CancellationToken.None), Is.False);
        Assert.That(pilot.Enabled, Is.False);
    }

    private static async Task<(ScannerRig Rig, CandidatePilot Pilot)> Rig(bool enabled, TimeSpan? age = null, bool quietStart = true)
    {
        var strategy = Guid.NewGuid();
        CandidateSettings settings = Settings(strategy, age ?? TimeSpan.FromMinutes(2));
        settings.Enabled = enabled;
        var pilot = new CandidatePilot(settings);
        await pilot.RegisterAsync(new ProfileStore(), null, CancellationToken.None);
        var rig = new ScannerRig(candidates: pilot);
        await rig.Enable("close-up", "8h", id: strategy);
        await rig.Start();
        if (quietStart)
        {
            rig.Scanner.Quiet();
        }

        return (rig, pilot);
    }

    private static CandidateSettings Settings(Guid strategy, TimeSpan age)
    {
        return new CandidateSettings
        {
            Enabled = true,
            Version = "pilot-1",
            Symbols = ["BTCUSDT", "SOLUSDT"],
            MaxIdeaAge = age,
            Combos = [new CandidateComboSettings { StrategyId = strategy.ToString(), StrategyVersion = "4", Timeframe = "1h", Side = "long" }]
        };
    }

    /// <summary>
    ///     The profiles kept by version; nothing else of the journal is used by the scanner.
    /// </summary>
    private sealed class ProfileStore : ICandidateRepository
    {
        public Dictionary<string, string> Kept { get; } = [];

        public Task<bool> RegisterProfileAsync(string version, string fingerprint, string content, CancellationToken cancellationToken)
        {
            Kept.TryAdd(version, fingerprint);
            return Task.FromResult(Kept[version] == fingerprint);
        }

        public Task<string?> ProfileAsync(string version, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<CandidateEvent>> PendingAsync(int limit, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<CandidateEvent>> GroupEventsAsync(string symbol, DateTimeOffset moment, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<(Guid? Representative, Guid? Attempt)?> GroupDecisionAsync(string symbol, DateTimeOffset moment, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<CandidateDecisionResult> DecideAsync(CandidateGroupDecision decision, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<bool> LateAsync(Guid ideaId, CandidateReason reason, Guid? representative, Guid? attempt, DateTimeOffset decidedAt, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<int> UsedAsync(DateOnly day, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<CandidateAttempt?> ActiveAsync(string symbol, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<CandidateAttempt>> AttemptsAsync(IReadOnlyCollection<CandidateAttemptState> states, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<CandidateAttempt?> FindAttemptAsync(Guid id, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<bool> SaveAttemptAsync(CandidateAttempt attempt, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<bool> AnyWorkAsync(CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<ListPage<CandidateRow>> ListAsync(CandidateListQuery query, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<CandidateSummary> SummaryAsync(CandidateListQuery query, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<string>> VersionsAsync(CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }
    }
}
