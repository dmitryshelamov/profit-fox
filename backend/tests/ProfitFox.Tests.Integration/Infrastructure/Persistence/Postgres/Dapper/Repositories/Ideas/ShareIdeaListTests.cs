using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Ideas.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Lists;
using ProfitFox.Domain.ValueObjects.Lists.Enums;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Scoring;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Ideas;


namespace ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.Dapper.Repositories.Ideas;

/// <summary>
///     Change add-moex-ideas, tasks 5.2 and 6.1: spec idea-score «Итоги по баллу без смешения валют» and spec strategy-ideas
///     «Идеи акций в списках и сводке» in the store — the sums in USDT and in roubles apart, the summary by exchange, the
///     order «до срока» with an end not known yet.
/// </summary>
[NonParallelizable]
public sealed class ShareIdeaListTests
{
    private static readonly Guid Breakout = Guid.NewGuid();
    private IIdeaRepository _ideas = null!;

    [SetUp]
    public async Task Empty()
    {
        await BenchDatabase.Reset();
        _ideas = BenchServices.Get<IIdeaRepository>();
        await BenchServices.Get<ILabelWeightRepository>().SetAsync(new LabelWeight("упала за сутки", 1, 0), CancellationToken.None);
        await BenchServices.Get<ILabelWeightRepository>().SetAsync(new LabelWeight("⚡ всплеск", 0, 0), CancellationToken.None);
        await BenchServices.Get<IMarketPairRepository>().ReplaceAsync(
            [
                new MarketPair("SBER", 300, 0, 0, 0, 1_000_000, null, null, null, null, IdeaGenerator.Noon, InstrumentKind.Moex),
                new MarketPair("GAZP", 150, 0, 0, 0, 1_000_000, null, null, null, null, IdeaGenerator.Noon, InstrumentKind.Moex),
                new MarketPair("BTCUSDT", 96000, 0, 0, 0, 1_000_000_000, 1, 1, 0.0001m, null, IdeaGenerator.Noon)
            ],
            CancellationToken.None);
    }

    [Test]
    public async Task The_score_of_an_idea_of_a_share_is_the_sum_of_the_weights_of_its_labels()
    {
        Idea idea = await Add(Share("SBER", labels: ["упала за сутки", "⚡ всплеск"]));

        Assert.That((await _ideas.FindAsync(idea.Id, CancellationToken.None))!.Score, Is.EqualTo(1m));
    }

    [Test]
    public async Task One_score_carries_the_sum_in_USDT_and_the_sum_in_roubles_apart()
    {
        await Add(IdeaGenerator.Generate(symbol: "BTCUSDT", side: EntrySide.Long, labels: ["упала за сутки"]), result: 0.06, sum: 6);
        await Add(Share("SBER", labels: ["упала за сутки"]), result: -0.004, sum: -40);

        IReadOnlyList<IdeaScoreRow> all = await _ideas.ScoresAsync(Query(IdeaListKind.Closed), CancellationToken.None);
        IReadOnlyList<IdeaScoreRow> moex = await _ideas.ScoresAsync(Query(IdeaListKind.Closed) with { PairKind = InstrumentKind.Moex }, CancellationToken.None);

        IdeaScoreRow row = all.Single();
        Assert.That((row.From, row.Ideas, row.Sum, row.SumRub), Is.EqualTo((1m, 2, (double?)6.0, (double?)-40.0)));
        Assert.That(row.Mean, Is.EqualTo(0.028).Within(1e-12), "the mean counts every idea of the score");
        Assert.That(moex.Select(score => (score.Ideas, score.Sum, score.SumRub)), Is.EqualTo(new[] { (1, (double?)null, (double?)-40.0) }), "no sum in USDT among the shares");
    }

    [Test]
    public async Task A_strategy_on_two_exchanges_has_two_rows_in_the_summary_and_one_count()
    {
        foreach (string symbol in new[] { "BTCUSDT", "ETHUSDT", "SOLUSDT" })
        {
            await Add(IdeaGenerator.Generate(Breakout, "breakout-long", 7, symbol, TimeSpan.FromHours(1), EntrySide.Long), result: 0.01, sum: 1);
        }

        foreach (string symbol in new[] { "SBER", "GAZP" })
        {
            await Add(Share(symbol), result: 0.02, sum: 200);
        }

        ListPage<IdeaSummary> summary = await _ideas.SummaryAsync(Query(IdeaListKind.Closed) with { Order = new ListOrder("ideas", Descending: true, 1, 50) }, CancellationToken.None);
        IReadOnlyList<IdeaStrategyCount> counts = await _ideas.StrategyCountsAsync(Query(IdeaListKind.Closed), CancellationToken.None);

        Assert.That(summary.Items.Select(row => (row.Strategy, row.Exchange, row.Ideas, row.Sum, row.SumRub)), Is.EquivalentTo(new[]
        {
            ("breakout-long", "bybit", 3, (double?)3.0, (double?)null),
            ("breakout-long", "tinvest", 2, (double?)null, (double?)400.0)
        }));
        Assert.That(counts.Single().Ideas, Is.EqualTo(5), "the count of a strategy is of both exchanges");
    }

    [Test]
    public async Task An_open_idea_of_a_share_without_an_end_sorts_last_by_the_time_left_and_touches_every_window_after_its_moment()
    {
        Idea known = await Add(Share("SBER", until: IdeaGenerator.Noon.AddDays(2)));
        Idea unknown = await Add(Share("GAZP"));
        Idea pair = await Add(IdeaGenerator.Generate(symbol: "BTCUSDT"));

        ListPage<Idea> byLeft = await _ideas.ListAsync(Query(IdeaListKind.Open) with { Order = new ListOrder("left", Descending: false, 1, 50) }, CancellationToken.None);
        ListPage<Idea> window = await _ideas.ListAsync(Query(IdeaListKind.Open) with { From = IdeaGenerator.Noon.AddDays(5) }, CancellationToken.None);

        Assert.That(byLeft.Items.Select(idea => idea.Id), Is.EqualTo(new[] { pair.Id, known.Id, unknown.Id }));
        Assert.That(window.Items.Select(idea => idea.Id), Is.EqualTo(new[] { unknown.Id }), "an end not known yet is no end");
    }

    private static IdeaListQuery Query(IdeaListKind kind)
    {
        return new IdeaListQuery(kind, new ListOrder("moment", Descending: true, 1, 50), null, null, null, null, null, null, false, false, null, null, null, []);
    }

    private async Task<Idea> Add(Idea idea, double? result = null, double? sum = null)
    {
        await _ideas.AddAsync(idea, CancellationToken.None);
        if (result is { } outcome)
        {
            idea.State = IdeaState.Closed;
            idea.ExitTime = DateTimeOffset.UtcNow.AddHours(-1);
            idea.ExitReason = ExitReason.Time;
            idea.Result = outcome;
            if (idea.Exchange == ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange.TInvest)
            {
                idea.ResultRub = sum;
            }
            else
            {
                idea.ResultUsdt = sum;
            }

            await _ideas.SaveAsync(idea, CancellationToken.None);
        }

        return idea;
    }

    private static Idea Share(string symbol, IReadOnlyList<string>? labels = null, DateTimeOffset? until = null)
    {
        return new Idea
        {
            Id = Guid.NewGuid(),
            StrategyId = Breakout,
            StrategyName = "breakout-long",
            StrategyVersion = 7,
            Timeframe = TimeSpan.FromHours(1),
            Symbol = symbol,
            Exchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange.TInvest,
            Side = EntrySide.Long,
            Moment = IdeaGenerator.Noon,
            Size = 10_000,
            After = TimeSpan.FromHours(4),
            Until = until,
            CandleClose = 300,
            Labels = labels ?? []
        };
    }
}
