namespace ProfitFox.Domain.Entities.Candidates.Enums;

/// <summary>
///     The state of a virtual attempt and of its position: waiting for the entry, open (the exit may be known and not priced
///     yet), closed with a result, unfilled, expired without a fit snapshot, or short of data with no result.
/// </summary>
public enum CandidateAttemptState
{
    Waiting,
    Open,
    Closed,
    Unfilled,
    Expired,
    Insufficient
}
