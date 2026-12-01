using System.Collections.Frozen;

using ProfitFox.Application.Ports.Exchange;

namespace ProfitFox.Infrastructure.Clients.TInvest;

/// <summary>
///     The dictionary of the refusals of the broker (change take-moex-idea-trades, design.md, decision 14): the broker sends
///     a number in <c>Status.Detail</c> and no text, so the reason on the screen is the phrase of the bench for the number, and
///     the number always stands next to the phrase.
/// </summary>
internal static class TInvestRefusals
{
    /// <summary>
    ///     The refusals with the decision of the broker: for an entry the trade is cancelled, for a close it stays open, for a
    ///     stop order the guard of the stop is told.
    /// </summary>
    public static readonly FrozenSet<string> Decided = new[]
    {
        "30034", "30042", "30051", "30052", "30079", "30015", "30016", "30080", "30017", "30018", "30100", "30078"
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> Phrases = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["30034"] = "не хватает денег или бумаг",
        ["30042"] = "не хватает обеспечения для маржинальной сделки",
        ["30051"] = "маржинальная торговля счёту недоступна",
        ["30052"] = "инструмент сейчас недоступен для торгов",
        ["30079"] = "инструмент сейчас недоступен для торгов",
        ["30015"] = "брокер не принял количество",
        ["30016"] = "брокер не принял количество",
        ["30080"] = "брокер не принял количество",
        ["30017"] = "брокер не принял цену",
        ["30018"] = "брокер не принял цену",
        ["30100"] = "брокер не принял цену",
        ["30078"] = "брокер не принял цену",
        ["30098"] = "сессия закрыта",
        ["30099"] = "цена вне разрешённого коридора",
        ["30057"] = "запрос уже принят брокером",
        ["50005"] = "заявка не найдена"
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    ///     Whether the number is one the bench knows a phrase for.
    /// </summary>
    public static bool Known(string code)
    {
        return Phrases.ContainsKey(code);
    }

    /// <summary>
    ///     Whether the refusal is for now: the session is closed, or the price is out of the band (<c>30098</c>, <c>30099</c>).
    /// </summary>
    public static bool Temporary(string? code)
    {
        return code is ShareBrokerCodes.SessionClosed or ShareBrokerCodes.OutOfBand;
    }

    /// <summary>
    ///     The reason of the bench for the number: the phrase with the number — «инструмент сейчас недоступен для торгов (код
    ///     30079)» —, and «брокер отказал, код N» for a number it does not know.
    /// </summary>
    public static string Reason(string code)
    {
        return Phrases.TryGetValue(code, out string? phrase) ? $"{phrase} (код {code})" : $"брокер отказал, код {code}";
    }
}
