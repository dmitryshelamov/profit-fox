using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Graph.Enums;

namespace ProfitFox.Application.Services.Candidates;

/// <summary>
///     A combination of the section <c>Candidates</c>: the id of a strategy, its version, a timeframe (<c>4h</c>) and a side
///     (<c>long</c> or <c>short</c>).
/// </summary>
public sealed class CandidateComboSettings
{
    public Guid StrategyId { get; set; }

    public int StrategyVersion { get; set; }

    public string Timeframe { get; set; } = "";

    public string Side { get; set; } = "";
}

/// <summary>
///     The section <c>Candidates</c> of the Worker (change add-idea-candidate-shadow, design.md, decisions 1 and 2): whether the
///     pilot takes new decisions — off by default, with no pairs —, the profile of the rule, and how the processor works: the
///     budget of public requests a minute, how many go at once, the limit of one request, the pause after a refusal for the
///     limit of requests, the pause between passes and, while the pilot is off, between looks for attempts left to finish.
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

    public TimeSpan MaxBookAge { get; set; } = TimeSpan.FromSeconds(3);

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
    ///     The profile of the section; a side other than <c>long</c> and <c>short</c> is told by <see cref="Problems" />.
    /// </summary>
    public CandidateProfile Profile()
    {
        return new CandidateProfile
        {
            Version = Version.Trim(),
            Symbols = [.. Symbols.Select(symbol => symbol.Trim().ToUpperInvariant())],
            Combos = [.. Combos.Select(combo => new CandidateCombo(combo.StrategyId, combo.StrategyVersion, combo.Timeframe.Trim(), Side(combo.Side) ?? EntrySide.Long))],
            NotionalUsdt = NotionalUsdt,
            TakerFee = TakerFee,
            ExtraCostBps = ExtraCostBps,
            MaxIdeaAge = MaxIdeaAge,
            MaxBookAge = MaxBookAge,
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
        problems.AddRange(Combos.Where(combo => Side(combo.Side) is null).Select(combo => $"Candidates:Combos has the side «{combo.Side}»: long or short."));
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
