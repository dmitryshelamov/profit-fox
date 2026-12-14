using ProfitFox.Domain.Entities.Candidates;
using ProfitFox.Domain.Entities.Candidates.Enums;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Lists;

namespace ProfitFox.Domain.Repositories;

/// <summary>
///     The journal of the shadow selection (change add-idea-candidate-shadow, design.md, decisions 1–5): the profiles by
///     version, the events of the fresh ideas, the groups and their decisions, the virtual attempts with their positions and
///     the places of the daily limits. The events are written by <see cref="IIdeaRepository.AddAsync" />. A decision and every
///     transition of an attempt is written once, whoever writes it again.
/// </summary>
public interface ICandidateRepository
{
    /// <summary>
    ///     Keeps the content of a version of the profile; false when the version is kept with another fingerprint already — one
    ///     version is one content for good.
    /// </summary>
    Task<bool> RegisterProfileAsync(string version, string fingerprint, string content, CancellationToken cancellationToken);

    /// <summary>
    ///     The content of a version of the profile; null when it is not kept.
    /// </summary>
    Task<string?> ProfileAsync(string version, CancellationToken cancellationToken);

    /// <summary>
    ///     At most <paramref name="limit" /> events with no decision, the earliest first.
    /// </summary>
    Task<IReadOnlyList<CandidateEvent>> PendingAsync(int limit, CancellationToken cancellationToken);

    /// <summary>
    ///     Every event of the pair and the candle, decided or not.
    /// </summary>
    Task<IReadOnlyList<CandidateEvent>> GroupEventsAsync(string symbol, DateTimeOffset moment, CancellationToken cancellationToken);

    /// <summary>
    ///     The decision of the group of the pair and the candle: its representative and its attempt; null while it is not
    ///     decided.
    /// </summary>
    Task<(Guid? Representative, Guid? Attempt)?> GroupDecisionAsync(string symbol, DateTimeOffset moment, CancellationToken cancellationToken);

    /// <summary>
    ///     Writes the decision of a group in one transaction (design.md, decision 2): with an attempt, the pair has to hold no
    ///     active attempt and the UTC day of the attempt a free place of the limit, which the attempt then takes for good. A
    ///     group decided already gets the events as late.
    /// </summary>
    Task<CandidateDecisionResult> DecideAsync(CandidateGroupDecision decision, CancellationToken cancellationToken);

    /// <summary>
    ///     Writes the event as late for the decided group of its pair and candle; false when it has a decision already.
    /// </summary>
    Task<bool> LateAsync(Guid ideaId, CandidateReason reason, Guid? representative, Guid? attempt, DateTimeOffset decidedAt, CancellationToken cancellationToken);

    /// <summary>
    ///     How many places of the limit of the UTC day are taken.
    /// </summary>
    Task<int> UsedAsync(DateOnly day, CancellationToken cancellationToken);

    /// <summary>
    ///     The active attempt of the pair; null when it has none.
    /// </summary>
    Task<CandidateAttempt?> ActiveAsync(string symbol, CancellationToken cancellationToken);

    /// <summary>
    ///     The attempts in the states, the earliest decided first.
    /// </summary>
    Task<IReadOnlyList<CandidateAttempt>> AttemptsAsync(IReadOnlyCollection<CandidateAttemptState> states, CancellationToken cancellationToken);

    Task<CandidateAttempt?> FindAttemptAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    ///     Writes what changed in the attempt if it is still at its <see cref="CandidateAttempt.Revision" />, which goes one up;
    ///     false when another writer moved it first.
    /// </summary>
    Task<bool> SaveAttemptAsync(CandidateAttempt attempt, CancellationToken cancellationToken);

    /// <summary>
    ///     Whether anything is left to the processor: an event with no decision or an active attempt.
    /// </summary>
    Task<bool> AnyWorkAsync(CancellationToken cancellationToken);

    Task<ListPage<CandidateRow>> ListAsync(CandidateListQuery query, CancellationToken cancellationToken);

    Task<CandidateSummary> SummaryAsync(CandidateListQuery query, CancellationToken cancellationToken);

    /// <summary>
    ///     The versions of the profile the journal holds, the newest first.
    /// </summary>
    Task<IReadOnlyList<string>> VersionsAsync(CancellationToken cancellationToken);
}
