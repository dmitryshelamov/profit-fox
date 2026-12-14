namespace ProfitFox.Domain.ValueObjects.Candidates;

/// <summary>
///     What the scanner gives with a fresh idea of the pilot (change add-idea-candidate-shadow, design.md, decision 2): the
///     version of the profile and its fingerprint — an event is written only while the stored profile of that version has that
///     content —, the moment the idea became available and the priority of its combination.
/// </summary>
public sealed record CandidateIntake(string ProfileVersion, string Fingerprint, DateTimeOffset AvailableAt, int Priority);
