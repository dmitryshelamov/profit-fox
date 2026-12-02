using ProfitFox.Domain.ValueObjects.Graph.Enums;

namespace ProfitFox.Domain.ValueObjects.Candidates;

/// <summary>
///     A combination of the pilot (change add-idea-candidate-shadow, design.md, decision 1): the id of a strategy, its version,
///     a timeframe as the ideas write it (<c>4h</c>) and a side; a field that is null is «*», any value (change
///     use-live-book-in-candidate-pilot, design.md, decision 6), so a combination of «*» only takes every strategy, its new
///     versions, every timeframe and both sides. The order of the combinations in the profile is their priority.
/// </summary>
public sealed record CandidateCombo(Guid? StrategyId, int? StrategyVersion, string? Timeframe, EntrySide? Side)
{
    /// <summary>
    ///     How a field of the section says «any».
    /// </summary>
    public const string Any = "*";

    public bool Matches(Guid strategyId, int strategyVersion, string timeframe, EntrySide side)
    {
        return (StrategyId is null || StrategyId == strategyId)
               && (StrategyVersion is null || StrategyVersion == strategyVersion)
               && (Side is null || Side == side)
               && (Timeframe is null || string.Equals(Timeframe, timeframe, StringComparison.Ordinal));
    }
}

/// <summary>
///     The rule of the shadow selection of Bybit (change add-idea-candidate-shadow, design.md, decision 1): an explicit id of
///     the version, the pairs and the combinations of the pilot by priority, the virtual notional, the taker fee, the reserve
///     of extra costs and the limits of the age of an idea, of the time left, of the spread, of the adverse
///     move and of the slippage, the least ratio of the net result at the target to the risk at the stop, the delay of the
///     virtual entry, the windows of the group and of the exit, and the daily limit of attempts. A decision and its virtual
///     position keep the version they were made by; one id is one content for good. The live book has no limit of age: it is
///     fit while its subscription is synced (change use-live-book-in-candidate-pilot, design.md, decision 1).
/// </summary>
public sealed record CandidateProfile
{
    public required string Version { get; init; }

    /// <summary>
    ///     The USDT perpetuals of Bybit of the pilot, such as <c>BTCUSDT</c>, or «*» alone: every linear USDT perpetual of Bybit,
    ///     the new ones too (change use-live-book-in-candidate-pilot, design.md, decision 6).
    /// </summary>
    public required IReadOnlyList<string> Symbols { get; init; }

    /// <summary>
    ///     The combinations of the pilot, the first one the highest priority.
    /// </summary>
    public required IReadOnlyList<CandidateCombo> Combos { get; init; }

    public decimal NotionalUsdt { get; init; } = 100m;

    /// <summary>
    ///     The taker fee as a fraction of the notional, paid on the entry and on the exit.
    /// </summary>
    public decimal TakerFee { get; init; } = 0.00055m;

    /// <summary>
    ///     The reserve of extra costs in basis points of the entry notional: a check of the admission, not a part of the result.
    /// </summary>
    public decimal ExtraCostBps { get; init; } = 5m;

    /// <summary>
    ///     How old an idea may be, from the close of its candle, to be decided on and entered.
    /// </summary>
    public TimeSpan MaxIdeaAge { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    ///     How much time to the end of the idea the admission and the entry need at least.
    /// </summary>
    public TimeSpan MinTimeLeft { get; init; } = TimeSpan.FromMinutes(30);

    public decimal MaxSpreadBps { get; init; } = 10m;

    /// <summary>
    ///     How far the price of execution may move against the side from the close of the candle of the idea, in basis points.
    /// </summary>
    public decimal MaxAdverseBps { get; init; } = 30m;

    /// <summary>
    ///     How far the average price of the visible depth may be from the best level of its side, in basis points.
    /// </summary>
    public decimal MaxSlippageBps { get; init; } = 10m;

    /// <summary>
    ///     The least ratio of the net result at the target to the risk at the stop.
    /// </summary>
    public decimal MinRewardRisk { get; init; } = 1m;

    /// <summary>
    ///     How long after the decision the virtual entry is asked.
    /// </summary>
    public TimeSpan EntryDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    ///     How long after the delay an attempt may wait for a fit book before it expires.
    /// </summary>
    public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    ///     How long the group of a pair and a candle collects ideas after the first one came.
    /// </summary>
    public TimeSpan GroupWindow { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    ///     How long after the trade of a trigger, or after the end of the position, its exit may be priced.
    /// </summary>
    public TimeSpan ExitWindow { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>
    ///     How long after the exit the payments of funding may still come before the result is short of them.
    /// </summary>
    public TimeSpan FundingWait { get; init; } = TimeSpan.FromMinutes(10);

    public int MaxAttemptsPerUtcDay { get; init; } = 5;

    /// <summary>
    ///     The levels of each side of the live book the checks walk and the journal keeps (25 for the pilot), at most the 50 of
    ///     the subscription.
    /// </summary>
    public int BookDepth { get; init; } = 25;

    /// <summary>
    ///     The levels a side of the live book of a pair (<c>orderbook.50</c>).
    /// </summary>
    public const int MaxBookDepth = 50;

    /// <summary>
    ///     The priority of the combination of the idea, 0 the highest; null when the idea is not of the pilot.
    /// </summary>
    public int? Priority(Guid strategyId, int strategyVersion, string timeframe, EntrySide side)
    {
        for (int index = 0; index < Combos.Count; index++)
        {
            if (Combos[index].Matches(strategyId, strategyVersion, timeframe, side))
            {
                return index;
            }
        }

        return null;
    }

    /// <summary>
    ///     Whether the profile takes every linear USDT perpetual of Bybit.
    /// </summary>
    public bool AllPairs => Symbols is [CandidateCombo.Any];

    public bool Covers(string symbol)
    {
        return AllPairs ? symbol.EndsWith("USDT", StringComparison.Ordinal) : Symbols.Contains(symbol, StringComparer.Ordinal);
    }

    /// <summary>
    ///     What is wrong with an enabled profile; empty when it can run.
    /// </summary>
    public IReadOnlyList<string> Problems()
    {
        List<string> problems = [];
        if (string.IsNullOrWhiteSpace(Version))
        {
            problems.Add("Candidates:Version is empty.");
        }

        if (Symbols.Count == 0)
        {
            problems.Add("Candidates:Symbols is empty.");
        }

        if (Symbols.Count > 1 && Symbols.Contains(CandidateCombo.Any, StringComparer.Ordinal))
        {
            problems.Add("Candidates:Symbols mixes «*» with pairs: «*» takes every pair and goes alone.");
        }

        foreach (string symbol in Symbols.Where(symbol => symbol != CandidateCombo.Any))
        {
            if (string.IsNullOrWhiteSpace(symbol) || !symbol.EndsWith("USDT", StringComparison.Ordinal) || symbol != symbol.Trim().ToUpperInvariant())
            {
                problems.Add($"Candidates:Symbols has «{symbol}», not a USDT perpetual of Bybit such as BTCUSDT.");
            }
        }

        if (Symbols.Distinct(StringComparer.Ordinal).Count() != Symbols.Count)
        {
            problems.Add("Candidates:Symbols repeats a pair.");
        }

        if (Combos.Count == 0)
        {
            problems.Add("Candidates:Combos is empty.");
        }

        if (Combos.Distinct().Count() != Combos.Count)
        {
            problems.Add("Candidates:Combos repeats a combination.");
        }

        foreach (CandidateCombo combo in Combos)
        {
            if (combo.StrategyId == Guid.Empty || combo.StrategyVersion < 1 || (combo.Timeframe is not null && string.IsNullOrWhiteSpace(combo.Timeframe)))
            {
                problems.Add($"Candidates:Combos has a combination without a strategy, a version or a timeframe ({combo.StrategyId}, {combo.StrategyVersion}, «{combo.Timeframe}»): give each or «*».");
            }
        }

        Positive(problems, NotionalUsdt, nameof(NotionalUsdt));
        NotNegative(problems, TakerFee, nameof(TakerFee));
        if (TakerFee >= 0.01m)
        {
            problems.Add("Candidates:TakerFee is a fraction: 0.00055 is 0.055 %.");
        }

        NotNegative(problems, ExtraCostBps, nameof(ExtraCostBps));
        Positive(problems, MaxSpreadBps, nameof(MaxSpreadBps));
        Positive(problems, MaxAdverseBps, nameof(MaxAdverseBps));
        Positive(problems, MaxSlippageBps, nameof(MaxSlippageBps));
        Positive(problems, MinRewardRisk, nameof(MinRewardRisk));
        Positive(problems, MaxIdeaAge, nameof(MaxIdeaAge));
        NotNegative(problems, MinTimeLeft, nameof(MinTimeLeft));
        NotNegative(problems, EntryDelay, nameof(EntryDelay));
        Positive(problems, AttemptTimeout, nameof(AttemptTimeout));
        NotNegative(problems, GroupWindow, nameof(GroupWindow));
        Positive(problems, ExitWindow, nameof(ExitWindow));
        NotNegative(problems, FundingWait, nameof(FundingWait));
        if (GroupWindow >= MaxIdeaAge)
        {
            problems.Add("Candidates:GroupWindow has to be shorter than MaxIdeaAge.");
        }

        if (MaxAttemptsPerUtcDay < 1)
        {
            problems.Add("Candidates:MaxAttemptsPerUtcDay has to be at least 1.");
        }

        if (BookDepth is < 1 or > MaxBookDepth)
        {
            problems.Add($"Candidates:BookDepth has to be from 1 to {MaxBookDepth}, the depth of the subscription.");
        }

        return problems;
    }

    private static void Positive(List<string> problems, decimal value, string name)
    {
        if (value <= 0)
        {
            problems.Add($"Candidates:{name} has to be above zero.");
        }
    }

    private static void NotNegative(List<string> problems, decimal value, string name)
    {
        if (value < 0)
        {
            problems.Add($"Candidates:{name} cannot be below zero.");
        }
    }

    private static void Positive(List<string> problems, TimeSpan value, string name)
    {
        if (value <= TimeSpan.Zero)
        {
            problems.Add($"Candidates:{name} has to be above zero.");
        }
    }

    private static void NotNegative(List<string> problems, TimeSpan value, string name)
    {
        if (value < TimeSpan.Zero)
        {
            problems.Add($"Candidates:{name} cannot be below zero.");
        }
    }
}
