using Dapper;

using Npgsql;

using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Ideas.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Ideas;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.Dapper.Repositories.Ideas;

/// <summary>
///     Change add-moex-ideas, task 3.1: an idea carries its exchange, its currency, the stored end of its time and its outcome
///     in roubles; an idea of before is one of Bybit in USDT with the end at its moment and time.
/// </summary>
[NonParallelizable]
public sealed class ShareIdeaRepositoryTests
{
    private IIdeaRepository _ideas = null!;

    [SetUp]
    public async Task Empty()
    {
        await BenchDatabase.Reset();
        _ideas = BenchServices.Get<IIdeaRepository>();
    }

    [Test]
    public async Task An_idea_of_before_reads_as_one_of_Bybit_in_USDT_with_its_end()
    {
        Idea idea = IdeaGenerator.Generate();
        await _ideas.AddAsync(idea, CancellationToken.None);
        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            // As the migration leaves a row written before it: the defaults of the exchange and the currency.
            await connection.ExecuteAsync("UPDATE ideas SET exchange = DEFAULT, currency = DEFAULT WHERE id = @Id", new { idea.Id });
            Assert.That(await connection.QuerySingleAsync<(string, string, DateTimeOffset?)>("SELECT exchange, currency, until FROM ideas WHERE id = @Id", new { idea.Id }),
                Is.EqualTo(("bybit", "USDT", (DateTimeOffset?)idea.Moment.AddHours(4))));
        }

        Idea read = (await _ideas.FindAsync(idea.Id, CancellationToken.None))!;

        Assert.That((read.Exchange, read.Currency, read.Until), Is.EqualTo((MarketExchange.Bybit, "USDT", (DateTimeOffset?)idea.Moment.AddHours(4))));
    }

    [Test]
    public async Task An_idea_of_a_share_is_written_without_an_end_and_gets_it_and_its_outcome_in_roubles_later()
    {
        Idea idea = Share();
        await _ideas.AddAsync(idea, CancellationToken.None);
        Idea written = (await _ideas.FindAsync(idea.Id, CancellationToken.None))!;

        idea.Until = idea.Moment.AddDays(9);
        idea.EntryRaw = 300;
        idea.EntryPrice = 300.15;
        idea.EntryTime = idea.Moment;
        idea.State = IdeaState.Closed;
        idea.ExitTime = idea.Moment.AddDays(9);
        idea.ExitReason = ExitReason.Time;
        idea.ExitRaw = 303;
        idea.Result = 0.009;
        idea.ResultRub = 90;
        await _ideas.SaveAllAsync([idea], CancellationToken.None);
        Idea closed = (await _ideas.FindAsync(idea.Id, CancellationToken.None))!;

        Assert.That((written.Exchange, written.Currency, written.Until), Is.EqualTo((MarketExchange.TInvest, "RUB", (DateTimeOffset?)null)));
        Assert.That((closed.Until, closed.ResultRub, closed.ResultUsdt), Is.EqualTo(((DateTimeOffset?)idea.Moment.AddDays(9), (double?)90.0, (double?)null)));
    }

    [Test]
    public async Task One_save_writes_the_end_and_the_outcome_in_roubles_too()
    {
        Idea idea = Share();
        await _ideas.AddAsync(idea, CancellationToken.None);
        idea.Until = idea.Moment.AddDays(2);
        idea.ResultRub = -40;

        await _ideas.SaveAsync(idea, CancellationToken.None);

        Idea read = (await _ideas.FindAsync(idea.Id, CancellationToken.None))!;
        Assert.That((read.Until, read.ResultRub), Is.EqualTo(((DateTimeOffset?)idea.Moment.AddDays(2), (double?)-40.0)));
    }

    private static Idea Share()
    {
        return new Idea
        {
            Id = Guid.NewGuid(),
            StrategyId = Guid.NewGuid(),
            StrategyName = "breakout-long",
            StrategyVersion = 7,
            Timeframe = TimeSpan.FromHours(4),
            Symbol = "SBER",
            Exchange = MarketExchange.TInvest,
            Side = EntrySide.Long,
            Moment = IdeaGenerator.Noon,
            Size = 10_000,
            After = TimeSpan.FromHours(96),
            Until = null,
            Stop = 0.02,
            CandleClose = 300
        };
    }
}
