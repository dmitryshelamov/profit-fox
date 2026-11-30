using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Services.Trades;

namespace ProfitFox.Tests.Unit.Domain.Services.Trades;

/// <summary>
///     Change hand-stop-over-loss-limit, task 2.1: the words of the sources of a stop, the stop set by hand among them
///     (design.md, decision 1).
/// </summary>
public sealed class TradeNamesStopSourceTests
{
    [Test]
    public void A_stop_set_by_hand_is_written_and_read_as_hand()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TradeNames.Of(StopSource.Hand), Is.EqualTo("hand"));
            Assert.That(TradeNames.Source("hand"), Is.EqualTo(StopSource.Hand));
        });
    }

    [Test]
    public void The_stop_of_the_idea_and_the_stop_at_the_limit_keep_their_words()
    {
        Assert.Multiple(() =>
        {
            Assert.That((TradeNames.Of(StopSource.Idea), TradeNames.Of(StopSource.Limit)), Is.EqualTo(("idea", "limit")));
            Assert.That((TradeNames.Source("idea"), TradeNames.Source("limit")), Is.EqualTo((StopSource.Idea, StopSource.Limit)));
            Assert.That(Enum.GetValues<StopSource>().Select(source => TradeNames.Source(TradeNames.Of(source))), Is.EqualTo(Enum.GetValues<StopSource>()));
        });
    }

    [Test]
    public void A_word_that_is_no_source_throws()
    {
        Assert.Throws<InvalidOperationException>(() => TradeNames.Source("foo"));
    }
}
