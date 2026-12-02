namespace ProfitFox.Domain.ValueObjects.Candidates;

/// <summary>
///     A reason of the journal of candidates: a code for filters and tests and the text the operator reads.
/// </summary>
public sealed record CandidateReason(string Code, string Text)
{
    public override string ToString()
    {
        return Text;
    }
}

/// <summary>
///     The reasons of the decisions, attempts and outcomes of the shadow selection (change add-idea-candidate-shadow, spec
///     idea-candidate-shadow; change use-live-book-in-candidate-pilot: a book not synced, a touch outside the trades seen).
/// </summary>
public static class CandidateReasons
{
    public static readonly CandidateReason Admitted = new CandidateReason("admitted", "Допущена к виртуальному входу");
    public static readonly CandidateReason Duplicate = new CandidateReason("duplicate", "Дубль");
    public static readonly CandidateReason Conflict = new CandidateReason("conflict", "Конфликт направлений");
    public static readonly CandidateReason Late = new CandidateReason("late", "Поздний сигнал: группа уже решена");
    public static readonly CandidateReason PairBusy = new CandidateReason("pair-busy", "На паре уже есть попытка или позиция");
    public static readonly CandidateReason DailyLimit = new CandidateReason("daily-limit", "Достигнут суточный лимит");
    public static readonly CandidateReason PilotOff = new CandidateReason("pilot-off", "Пилот выключен");
    public static readonly CandidateReason IdeaGone = new CandidateReason("idea-gone", "Идея не найдена");
    public static readonly CandidateReason IdeaClosed = new CandidateReason("idea-closed", "Идея уже закрыта");
    public static readonly CandidateReason IdeaStale = new CandidateReason("idea-stale", "Идея старше допустимого возраста");
    public static readonly CandidateReason TimeShort = new CandidateReason("time-short", "До срока идеи меньше запаса");
    public static readonly CandidateReason NoLevels = new CandidateReason("no-levels", "У идеи нет стопа или цели");
    public static readonly CandidateReason BookUnavailable = new CandidateReason("book-unavailable", "Стакан недоступен");
    public static readonly CandidateReason BookEmpty = new CandidateReason("book-empty", "Стакан пуст");
    public static readonly CandidateReason BookCrossed = new CandidateReason("book-crossed", "Стакан пересечён");
    public static readonly CandidateReason BookUnsynced = new CandidateReason("book-unsynced", "Стакан не синхронизирован");
    public static readonly CandidateReason Spread = new CandidateReason("spread", "Спред выше порога");
    public static readonly CandidateReason Depth = new CandidateReason("depth", "Видимой глубины не хватает на объём");
    public static readonly CandidateReason Slippage = new CandidateReason("slippage", "Проскальзывание по глубине выше порога");
    public static readonly CandidateReason Adverse = new CandidateReason("adverse", "Цена ушла против идеи дальше порога");
    public static readonly CandidateReason PastStop = new CandidateReason("past-stop", "Цена за стопом идеи");
    public static readonly CandidateReason PastTarget = new CandidateReason("past-target", "Цена за целью идеи");
    public static readonly CandidateReason RewardRisk = new CandidateReason("reward-risk", "Результат у цели после издержек мал к риску");
    public static readonly CandidateReason Budget = new CandidateReason("budget", "Бюджет запросов к бирже исчерпан");
    public static readonly CandidateReason Rules = new CandidateReason("rules", "Правила пары недоступны или пара не торгуется");
    public static readonly CandidateReason Minimum = new CandidateReason("minimum", "Номинал меньше минимума пары");
    public static readonly CandidateReason Expired = new CandidateReason("expired", "Срок попытки истёк без годного стакана");
    public static readonly CandidateReason Filled = new CandidateReason("filled", "Виртуальный вход исполнен");
    public static readonly CandidateReason Closed = new CandidateReason("closed", "Позиция завершена");
    public static readonly CandidateReason MinutesGap = new CandidateReason("minutes-gap", "Недостаточно данных: пропуск минут");
    public static readonly CandidateReason TouchInGap = new CandidateReason("touch-in-gap", "Недостаточно данных: касание уровня вне потока сделок");
    public static readonly CandidateReason ExitWindow = new CandidateReason("exit-window", "Недостаточно данных: окно выхода прошло без стакана под объём");
    public static readonly CandidateReason FundingGap = new CandidateReason("funding-gap", "Недостаточно данных: неполный фандинг");

    private static readonly Dictionary<string, CandidateReason> ByCode = typeof(CandidateReasons)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(field => field.FieldType == typeof(CandidateReason))
        .Select(field => (CandidateReason)field.GetValue(null)!)
        .ToDictionary(reason => reason.Code, StringComparer.Ordinal);

    /// <summary>
    ///     The reason of a code; an unknown code is its own text.
    /// </summary>
    public static CandidateReason Of(string code)
    {
        return ByCode.TryGetValue(code, out CandidateReason? reason) ? reason : new CandidateReason(code, code);
    }
}
