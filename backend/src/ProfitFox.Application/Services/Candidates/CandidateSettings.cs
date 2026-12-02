using System.Globalization;

using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Services.Candidates;

/// <summary>
///     A combination of the section <c>Candidates</c>: the id of a strategy, its version, a timeframe (<c>4h</c>) and a side
///     (<c>long</c> or <c>short</c>); each may be «*», any value (change use-live-book-in-candidate-pilot, design.md,
///     decision 6).
/// </summary>
public sealed class CandidateComboSettings
{
    public string StrategyId { get; set; } = "";

    public string StrategyVersion { get; set; } = "";

    public string Timeframe { get; set; } = "";

    public string Side { get; set; } = "";
}

/// <summary>
///     The section <c>Candidates</c> of the Worker (change add-idea-candidate-shadow, design.md, decisions 1 and 2): whether the
///     pilot takes new decisions — off by default, with no pairs —, the profile of the rule, and how the processor works: the
///     budget of public requests a minute (the rules of the pairs), how many go at once, the limit of one request, the pause
///     after a refusal for the limit of requests, the pause between passes and, while the pilot is off, between looks for
///     attempts left to finish, and how many pairs it may follow by the socket at once (change use-live-book-in-candidate-pilot,
///     design.md, decision 2).
/// </summary>
public sealed class CandidateSettings
{
    public bool Enabled { get; set; }

    public string Version { get; set; } = "";

    public List<string> Symbols { get; set; } = [];

    public List<CandidateComboSettings> Combos { get; set; } = [];

    public decimal NotionalUsdt { get; set; } = 100m;

    public decimal TakerFee { get; set; } = 0.00055m;

    public decimal ExtraCostBps { get; set; } = 5m;

    public TimeSpan MaxIdeaAge { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>
    ///     Removed with the REST book (change use-live-book-in-candidate-pilot, design.md, decision 1): the live book is fit while
    ///     its subscription is synced. Kept only so that a section that still sets it is refused, not silently read as before.
    /// </summary>
    public TimeSpan? MaxBookAge { get; set; }

    public TimeSpan MinTimeLeft { get; set; } = TimeSpan.FromMinutes(30);

    public decimal MaxSpreadBps { get; set; } = 10m;

    public decimal MaxAdverseBps { get; set; } = 30m;

    public decimal MaxSlippageBps { get; set; } = 10m;

    public decimal MinRewardRisk { get; set; } = 1m;

    public TimeSpan EntryDelay { get; set; } = TimeSpan.FromSeconds(2);

    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan GroupWindow { get; set; } = TimeSpan.FromSeconds(2);

    public TimeSpan ExitWindow { get; set; } = TimeSpan.FromMinutes(3);

    public TimeSpan FundingWait { get; set; } = TimeSpan.FromMinutes(10);

    public int MaxAttemptsPerUtcDay { get; set; } = 5;

    public int BookDepth { get; set; } = 25;

    public int RequestsPerMinute { get; set; } = 120;

    public int Parallelism { get; set; } = 2;

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(3);

    public TimeSpan LimitPause { get; set; } = TimeSpan.FromSeconds(10);

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    public TimeSpan IdlePollInterval { get; set; } = TimeSpan.FromSeconds(30);

    public int BatchSize { get; set; } = 100;

    /// <summary>
    ///     How many pairs the pilot follows by the socket at once; a pair over it has no book.
    /// </summary>
    public int MaxSubscriptions { get; set; } = 50;

    /// <summary>
    ///     How many new pairs a pass subscribes to at most, the most needed first: the subscriptions from the IP of the Worker
    ///     are paced.
    /// </summary>
    public int MaxOpeningsPerPass { get; set; } = 5;

    /// <summary>
    ///     How long the book of a needed pair may stay not synced before its subscription is opened anew.
    /// </summary>
    public TimeSpan MaxUnsynced { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    ///     The profile of the section; a side other than <c>long</c> and <c>short</c> is told by <see cref="Problems" />.
    /// </summary>
    public CandidateProfile Profile()
    {
        return new CandidateProfile
        {
            Version = Version.Trim(),
            Symbols = [.. Symbols.Select(symbol => symbol.Trim().ToUpperInvariant())],
            Combos = [.. Combos.Select(Combo)],
            NotionalUsdt = NotionalUsdt,
            TakerFee = TakerFee,
            ExtraCostBps = ExtraCostBps,
            MaxIdeaAge = MaxIdeaAge,
            MinTimeLeft = MinTimeLeft,
            MaxSpreadBps = MaxSpreadBps,
            MaxAdverseBps = MaxAdverseBps,
            MaxSlippageBps = MaxSlippageBps,
            MinRewardRisk = MinRewardRisk,
            EntryDelay = EntryDelay,
            AttemptTimeout = AttemptTimeout,
            GroupWindow = GroupWindow,
            ExitWindow = ExitWindow,
            FundingWait = FundingWait,
            MaxAttemptsPerUtcDay = MaxAttemptsPerUtcDay,
            BookDepth = BookDepth
        };
    }

    /// <summary>
    ///     What is wrong with an enabled section, the profile whole; nothing while the pilot is off.
    /// </summary>
    public IReadOnlyList<string> Problems()
    {
        if (!Enabled)
        {
            return [];
        }

        List<string> problems = [.. Profile().Problems()];
        foreach (CandidateComboSettings combo in Combos)
        {
            if (!IsAny(combo.StrategyId) && !Guid.TryParse(combo.StrategyId, out _))
            {
                problems.Add($"Candidates:Combos has the strategy «{combo.StrategyId}»: an id or «*».");
            }

            if (!IsAny(combo.StrategyVersion) && !int.TryParse(combo.StrategyVersion, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                problems.Add($"Candidates:Combos has the version «{combo.StrategyVersion}»: a number or «*».");
            }

            if (!IsAny(combo.Timeframe) && Timeframe(combo.Timeframe) is null)
            {
                problems.Add($"Candidates:Combos has the timeframe «{combo.Timeframe}»: one of {Timeframes.Listed} or «*».");
            }

            if (!IsAny(combo.Side) && Side(combo.Side) is null)
            {
                problems.Add($"Candidates:Combos has the side «{combo.Side}»: long, short or «*».");
            }
        }

        if (MaxBookAge is not null)
        {
            problems.Add("Candidates:MaxBookAge is removed: the live book is fit while its subscription is synced. Remove the setting.");
        }

        if (MaxSubscriptions < 1 || MaxOpeningsPerPass < 1)
        {
            problems.Add("Candidates:MaxSubscriptions and MaxOpeningsPerPass have to be at least 1.");
        }

        if (MaxUnsynced <= TimeSpan.Zero)
        {
            problems.Add("Candidates:MaxUnsynced has to be above zero.");
        }

        if (RequestsPerMinute < 1)
        {
            problems.Add("Candidates:RequestsPerMinute has to be at least 1.");
        }

        if (Parallelism < 1)
        {
            problems.Add("Candidates:Parallelism has to be at least 1.");
        }

        if (RequestTimeout <= TimeSpan.Zero || PollInterval <= TimeSpan.Zero || IdlePollInterval <= TimeSpan.Zero || LimitPause < TimeSpan.Zero)
        {
            problems.Add("Candidates:RequestTimeout, PollInterval and IdlePollInterval have to be above zero, LimitPause not below.");
        }

        if (BatchSize < 1)
        {
            problems.Add("Candidates:BatchSize has to be at least 1.");
        }

        return problems;
    }

    // A field of «*» is any value; one that does not read is a value no idea has, told by Problems.
    private static CandidateCombo Combo(CandidateComboSettings combo)
    {
        return new CandidateCombo(
            IsAny(combo.StrategyId) ? null : Guid.TryParse(combo.StrategyId, out Guid id) ? id : Guid.Empty,
            IsAny(combo.StrategyVersion) ? null : int.TryParse(combo.StrategyVersion, NumberStyles.None, CultureInfo.InvariantCulture, out int version) ? version : 0,
            IsAny(combo.Timeframe) ? null : Timeframe(combo.Timeframe) ?? combo.Timeframe.Trim(),
            IsAny(combo.Side) ? null : Side(combo.Side) ?? EntrySide.Long);
    }

    // The name of the timeframe as the ideas write it — «4H» is «4h» —; null when it is not a timeframe of the ideas.
    private static string? Timeframe(string text)
    {
        return Timeframes.TryParse(text.Trim().ToLowerInvariant(), out TimeSpan length) ? Timeframes.Name(length) : null;
    }

    private static bool IsAny(string text)
    {
        return text.Trim() == CandidateCombo.Any;
    }

    private static EntrySide? Side(string text)
    {
        return text.Trim().ToLowerInvariant() switch
        {
            "long" => EntrySide.Long,
            "short" => EntrySide.Short,
            _ => null
        };
    }
}
