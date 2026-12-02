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
///     not let the Worker start.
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
