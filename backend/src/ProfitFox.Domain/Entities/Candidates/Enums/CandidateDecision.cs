namespace ProfitFox.Domain.Entities.Candidates.Enums;

/// <summary>
///     The decision on an event of the pilot: none yet, admitted to a virtual attempt, skipped with a reason, a duplicate of the
///     representative of its group, a conflict of sides in its group, or late for a group decided already.
/// </summary>
public enum CandidateDecision
{
    Pending,
    Admitted,
    Skipped,
    Duplicate,
    Conflict,
    Late
}
