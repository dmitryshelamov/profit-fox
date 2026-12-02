using System.Text;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using ProfitFox.Application.Services.Candidates;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Tests.Integration.MarketData;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices;

/// <summary>
///     Change add-idea-candidate-shadow, tasks 1.1 and 2.1 (spec «Выключенный пилот»): a Worker with the default settings
///     holds the lane of the pilot with the pilot off and writes nothing of it; an enabled section with a wrong profile does
///     not let the Worker start; change use-live-book-in-candidate-pilot, task 1.3: the example of the README passes, and a
///     profile with the removed <c>MaxBookAge</c> is refused.
/// </summary>
[NonParallelizable]
public sealed class CandidateWorkerTests
{
    [SetUp]
    public async Task Empty()
    {
        await BenchDatabase.Reset();
    }

    [Test]
    public async Task A_Worker_with_the_default_settings_keeps_the_pilot_off()
    {
        await using MarketDataServer market = await MarketDataServer.Start();
        await using WorkerHost worker = await WorkerHost.Start(market, "candidates-1", runs: false);
        ICandidateLeaseRepository lease = worker.Services.GetRequiredService<ICandidateLeaseRepository>();

        await Poll.Until("the lane of the pilot holds its lease", async () => (await lease.StateAsync(CancellationToken.None)).Live);

        CandidatePilotState state = await lease.StateAsync(CancellationToken.None);
        Assert.That((state.Worker, state.Enabled, state.Version), Is.EqualTo(("candidates-1", false, (string?)null)));
        Assert.That(worker.Services.GetRequiredService<CandidatePilot>().Profile, Is.Null);
        Assert.That(await Application.Services.Candidates.CandidateBench.Count("candidate_profiles") + await Application.Services.Candidates.CandidateBench.Count("candidate_events"), Is.Zero);
    }

    /// <summary>
    ///     Change use-live-book-in-candidate-pilot, task 1.3: the example of the section «Кандидаты» of the README — every pair,
    ///     every combination, 100 attempts a day — passes the check a Worker makes at its start, read as the Worker reads it.
    /// </summary>
    [Test]
    public void The_example_of_the_README_passes_the_check_of_the_profile()
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Bench"] = BenchDatabase.ConnectionString,
            ["MarketData:GrpcUrl"] = "http://localhost:1",
            ["MarketData:RestUrl"] = "http://localhost:2/"
        });
        builder.Configuration.AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes("{" + ReadmeExample() + "}")));

        Assert.DoesNotThrow(() => ProfitFox.Worker.Program.Configure(builder));

        CandidateSettings settings = builder.Configuration.GetSection("Candidates").Get<CandidateSettings>()!;
        CandidateProfile profile = settings.Profile();
        Assert.That(settings.Problems(), Is.Empty);
        Assert.That((settings.Enabled, profile.AllPairs, profile.Combos, profile.MaxAttemptsPerUtcDay), Is.EqualTo((true, true, new[] { new CandidateCombo(null, null, null, null) }, 100)));
    }

    [Test]
    public void A_profile_that_still_sets_MaxBookAge_does_not_start()
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes("{" + ReadmeExample() + "}")));
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Bench"] = BenchDatabase.ConnectionString,
            ["MarketData:GrpcUrl"] = "http://localhost:1",
            ["MarketData:RestUrl"] = "http://localhost:2/",
            ["Candidates:MaxBookAge"] = "00:00:03"
        });

        InvalidOperationException? refused = Assert.Throws<InvalidOperationException>(() => ProfitFox.Worker.Program.Configure(builder));

        Assert.That(refused!.Message, Does.Contain("MaxBookAge is removed"));
    }

    // The first block of JSON of the section «Кандидаты» of the README.
    private static string ReadmeExample()
    {
        DirectoryInfo? folder = new(TestContext.CurrentContext.TestDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "README.md")))
        {
            folder = folder.Parent;
        }

        string readme = File.ReadAllText(Path.Combine(folder!.FullName, "README.md"));
        string section = readme[readme.IndexOf("## Кандидаты", StringComparison.Ordinal)..];
        int start = section.IndexOf("```json", StringComparison.Ordinal) + "```json".Length;
        return section[start..section.IndexOf("```", start, StringComparison.Ordinal)];
    }

    [Test]
    public void An_enabled_pilot_with_a_wrong_profile_does_not_start()
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Bench"] = BenchDatabase.ConnectionString,
            ["MarketData:GrpcUrl"] = "http://localhost:1",
            ["MarketData:RestUrl"] = "http://localhost:2/",
            ["Candidates:Enabled"] = "true",
            ["Candidates:Version"] = "pilot-1"
        });

        InvalidOperationException? refused = Assert.Throws<InvalidOperationException>(() => ProfitFox.Worker.Program.Configure(builder));

        Assert.That(refused!.Message, Does.Contain("Candidates:Symbols").And.Contain("Candidates:Combos"));
    }
}
