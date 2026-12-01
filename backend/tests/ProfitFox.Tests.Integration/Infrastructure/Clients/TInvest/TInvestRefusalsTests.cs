using ProfitFox.Infrastructure.Clients.TInvest;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.TInvest;

/// <summary>
///     Change take-moex-idea-trades, task 5.5 (design.md, decision 14): the dictionary of the refusals — the phrase of the bench
///     for each number the bench knows, always with the number, and «брокер отказал, код N» for any other.
/// </summary>
public sealed class TInvestRefusalsTests
{
    [TestCase("30034", "не хватает денег или бумаг")]
    [TestCase("30042", "не хватает обеспечения для маржинальной сделки")]
    [TestCase("30051", "маржинальная торговля счёту недоступна")]
    [TestCase("30052", "инструмент сейчас недоступен для торгов")]
    [TestCase("30079", "инструмент сейчас недоступен для торгов")]
    [TestCase("30015", "брокер не принял количество")]
    [TestCase("30016", "брокер не принял количество")]
    [TestCase("30080", "брокер не принял количество")]
    [TestCase("30017", "брокер не принял цену")]
    [TestCase("30018", "брокер не принял цену")]
    [TestCase("30100", "брокер не принял цену")]
    [TestCase("30078", "брокер не принял цену")]
    [TestCase("30098", "сессия закрыта")]
    [TestCase("30099", "цена вне разрешённого коридора")]
    public void Every_known_number_has_its_phrase_with_the_number_next_to_it(string code, string phrase)
    {
        Assert.That(TInvestRefusals.Known(code));
        Assert.That(TInvestRefusals.Reason(code), Is.EqualTo($"{phrase} (код {code})"));
    }

    // Spec «Неизвестный код».
    [Test]
    public void A_number_the_bench_does_not_know_is_told_as_a_refusal_with_its_number()
    {
        Assert.That(TInvestRefusals.Known("39999"), Is.False);
        Assert.That(TInvestRefusals.Reason("39999"), Is.EqualTo("брокер отказал, код 39999"));
    }

    [Test]
    public void The_refusals_with_the_decision_of_the_broker_are_the_twelve_of_the_table_and_only_two_are_for_now()
    {
        Assert.That(TInvestRefusals.Decided, Is.EquivalentTo(new[] { "30034", "30042", "30051", "30052", "30079", "30015", "30016", "30080", "30017", "30018", "30100", "30078" }));
        Assert.That(new[] { "30098", "30099", "30034", "30057", null }.Select(TInvestRefusals.Temporary), Is.EqualTo(new[] { true, true, false, false, false }));
    }
}
