using Microsoft.Extensions.Logging;

using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Services.Candidates;

/// <summary>
///     The pilot of the shadow selection as the scanner and the processor see it (change add-idea-candidate-shadow, design.md,
///     decisions 1 and 2): the profile of the section <c>Candidates</c> while it is enabled, kept by its version before it is
///     used; a version kept with another content leaves the pilot off.
/// </summary>
public sealed class CandidatePilot
{
    public CandidatePilot(CandidateSettings settings)
    {
        Settings = settings;
        if (settings.Enabled)
        {
            Profile = settings.Profile();
            Content = CandidateProfileJson.Serialize(Profile);
            Fingerprint = CandidateProfileJson.Fingerprint(Content);
        }
    }

    public CandidateSettings Settings { get; }

    /// <summary>
    ///     The profile of the section; null while the pilot is off.
    /// </summary>
    public CandidateProfile? Profile { get; }

    public string? Content { get; }

    public string? Fingerprint { get; }

    /// <summary>
    ///     Whether the profile is kept with this content: only then does the pilot take ideas and decide.
    /// </summary>
    public bool Registered { get; private set; }

    /// <summary>
    ///     Whether the version is kept with another content: the settings of the process do not change, so it is asked and told
    ///     once.
    /// </summary>
    public bool Refused { get; private set; }

    public bool Enabled => Profile is not null && Registered;

    /// <summary>
    ///     Keeps the profile by its version; with another content kept under the version the pilot stays off and the journal
    ///     says so.
    /// </summary>
    public async Task<bool> RegisterAsync(ICandidateRepository candidates, ILogger? logger, CancellationToken cancellationToken)
    {
        if (Profile is null || Registered || Refused)
        {
            return Registered;
        }

        Registered = await candidates.RegisterProfileAsync(Profile.Version, Fingerprint!, Content!, cancellationToken);
        Refused = !Registered;
        if (Refused)
        {
            logger?.LogError("The version {Version} of the profile of candidates is kept with another content: the pilot stays off. Give the changed profile a new version.", Profile.Version);
        }

        return Registered;
    }

    /// <summary>
    ///     The event to write with the first insert of the idea: only for a pair and a combination of the pilot, on the live
    ///     feed, not older than the limit of the profile; null otherwise.
    /// </summary>
    public CandidateIntake? Intake(Idea idea, bool live, DateTimeOffset now)
    {
        // Only the ideas of Bybit: an idea of a share of T-Invest is never of the pilot, whatever its ticker.
        if (!Enabled || !live || idea.Exchange != Exchange.Bybit || !Profile!.Covers(idea.Symbol) || now - idea.Moment > Profile.MaxIdeaAge || now < idea.Moment)
        {
            return null;
        }

        return Profile.Priority(idea.StrategyId, idea.StrategyVersion, Timeframes.Name(idea.Timeframe), idea.Side) is { } priority
            ? new CandidateIntake(Profile.Version, Fingerprint!, now, priority)
            : null;
    }
}
