using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using ProfitFox.Application.Services.Candidates;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Presentation.Contracts.Candidates;
using ProfitFox.Presentation.Contracts.Errors;
using ProfitFox.Tests.Integration.Application.Services.Candidates;
using ProfitFox.Tests.Integration.MarketData;

using static ProfitFox.Tests.Integration.Application.Services.Candidates.CandidateBench;

namespace ProfitFox.Tests.Integration.Presentation.Controllers;

/// <summary>
///     Change add-idea-candidate-shadow, task 4.1: <c>/api/ideas/candidates</c> — the journal a page at a time with its
///     filters, the summary with its denominators and no zero for a missing result, the state of the pilot, and 422 at the
///     field of a wrong choice; change use-live-book-in-candidate-pilot, task 5.1: the books of the moments and the trade of
///     the trigger on the row of the attempt, none on a duplicate.
/// </summary>
[NonParallelizable]
public sealed class CandidatesApiTests
{
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    private MarketDataServer _market = null!;
    private BenchTestApplication _api = null!;

    [SetUp]
    public async Task Start()
    {
        await BenchDatabase.Reset();
        _market = await MarketDataServer.Start();
        _api = new BenchTestApplication(_market);
    }

    [TearDown]
    public async Task Stop()
    {
        await _api.DisposeAsync();
        await _market.DisposeAsync();
    }

    [Test]
    public async Task A_fresh_bench_says_the_pilot_is_off_and_has_nothing()
    {
        CandidateSummaryResponse summary = (await _api.Http.GetFromJsonAsync<CandidateSummaryResponse>("/api/ideas/candidates/summary", Json))!;
        CandidatePageResponse page = (await _api.Http.GetFromJsonAsync<CandidatePageResponse>("/api/ideas/candidates", Json))!;

        Assert.That((summary.Pilot.Enabled, summary.Pilot.Live, summary.Versions.Count, summary.Funnel.Ideas, summary.Funnel.FillRate, summary.Funnel.MeanNet), Is.EqualTo((false, false, 0, 0, (double?)null, (decimal?)null)));
        Assert.That((page.Total, page.Items.Count, page.PageSize), Is.EqualTo((0, 0, 50)));
    }

    [Test]
    public async Task The_journal_tells_the_decision_the_attempt_and_the_virtual_result()
    {
        var bench = new CandidateBench();
        Idea idea = await bench.Born(Noon.AddSeconds(5));
        Idea duplicate = await bench.Born(Noon.AddSeconds(5), strategy: Other, version: 1);
        CandidateProcessor worker = bench.Worker();
        bench.Live.Set("BTCUSDT", 100.00m, 100.02m);
        await bench.At(Noon.AddSeconds(8), worker);
        bench.Live.Set("BTCUSDT", 100.01m, 100.03m);
        await bench.At(Noon.AddSeconds(11), worker);
        bench.Minutes("BTCUSDT", Noon, 12);
        bench.Live.Set("BTCUSDT", 103.10m, 103.12m, at: Noon.AddMinutes(10).AddSeconds(15));
        bench.Trade("BTCUSDT", 103.00m, Noon.AddMinutes(10).AddSeconds(15));
        await bench.At(Noon.AddMinutes(11).AddSeconds(30), worker);

        CandidatePageResponse closed = (await _api.Http.GetFromJsonAsync<CandidatePageResponse>("/api/ideas/candidates?state=closed&side=long&version=pilot-1", Json))!;
        CandidatePageResponse rejected = (await _api.Http.GetFromJsonAsync<CandidatePageResponse>("/api/ideas/candidates?state=rejected", Json))!;
        CandidateSummaryResponse summary = (await _api.Http.GetFromJsonAsync<CandidateSummaryResponse>($"/api/ideas/candidates/summary?from={Noon.ToUnixTimeMilliseconds()}&to={Noon.AddHours(1).ToUnixTimeMilliseconds()}", Json))!;

        CandidateResponse row = closed.Items.Single();
        Assert.That((row.IdeaId, row.Decision, row.State, row.Related, row.Attempt!.State, row.Attempt.ExitReason, row.Attempt.EntryPrice, row.Attempt.ExitPrice),
            Is.EqualTo((idea.Id, "admitted", "closed", new[] { duplicate.Id }, "closed", "target", (decimal?)100.03m, (decimal?)103.10m)));
        Assert.That(row.Attempt.Net, Is.Not.Null);
        Assert.That((row.Attempt.TriggerAt, row.Attempt.TriggerPrice, row.Attempt.ExitReason), Is.EqualTo(((long?)Noon.AddMinutes(10).AddSeconds(15).ToUnixTimeMilliseconds(), (decimal?)103.00m, "target")), "the trade at the level");
        Assert.That(row.Attempt.DecisionBook!.Bids[0], Is.EqualTo(new CandidateBookLevelResponse(100.00m, 10)));
        Assert.That((row.Attempt.EntryBook!.Asks[0], row.Attempt.EntryBook.ReceivedAt), Is.EqualTo((new CandidateBookLevelResponse(100.03m, 10), Noon.AddSeconds(11).ToUnixTimeMilliseconds())));
        Assert.That((row.Attempt.ExitBook!.Bids[0], row.Attempt.ExitBook.Bids.Count, row.Attempt.ExitBook.ExchangeAt), Is.EqualTo((new CandidateBookLevelResponse(103.10m, 10), 2, Noon.AddMinutes(10).AddSeconds(15).ToUnixTimeMilliseconds())));
        CandidateResponse dup = rejected.Items.Single();
        Assert.That((dup.IdeaId, dup.Decision, dup.Reason, dup.RepresentativeId, dup.Strategy, dup.Attempt), Is.EqualTo((duplicate.Id, "duplicate", "Дубль", (Guid?)idea.Id, "funding-short", (CandidateAttemptResponse?)null)), "a duplicate shows no result of its own");
        Assert.That((summary.Funnel.Ideas, summary.Funnel.Groups, summary.Funnel.Admitted, summary.Funnel.Duplicates, summary.Funnel.Filled, summary.Funnel.Closed, summary.Funnel.FillRate),
            Is.EqualTo((2, 1, 1, 1, 1, 1, (double?)1)));
        Assert.That(summary.Funnel.SumNet, Is.EqualTo(row.Attempt.Net));
        Assert.That(summary.ByVersion.Select(version => (version.Version, version.Funnel.Ideas)), Is.EqualTo(new[] { ("pilot-1", 2) }));
        Assert.That(summary.Rows.Select(combo => (combo.StrategyId, combo.Side, combo.Funnel.Ideas)), Is.EquivalentTo(new[] { (Strategy, "long", 1), (Other, "long", 1) }));
        Assert.That(summary.Reasons.Select(reason => (reason.Code, reason.Reason, reason.Count)), Is.EqualTo(new[] { ("duplicate", "Дубль", 1) }));
    }

    [Test]
    public async Task A_wrong_choice_answers_422_at_its_field()
    {
        HttpResponseMessage side = await _api.Http.GetAsync("/api/ideas/candidates?side=up");
        HttpResponseMessage size = await _api.Http.GetAsync("/api/ideas/candidates?pageSize=7&state=lost");

        Assert.That(side.StatusCode, Is.EqualTo(HttpStatusCode.UnprocessableEntity));
        Assert.That((await side.Content.ReadFromJsonAsync<ErrorResponse>(Json))!.Errors.Select(error => error.Field), Is.EqualTo(new[] { "side" }));
        Assert.That((await size.Content.ReadFromJsonAsync<ErrorResponse>(Json))!.Errors.Select(error => error.Field), Is.EquivalentTo(new[] { "state", "pageSize" }));
    }
}
