using ProfitFox.Domain.Entities.Candidates.Enums;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Domain.Entities.Candidates;

/// <summary>
///     A virtual attempt of the pilot and its virtual position (change add-idea-candidate-shadow, design.md, decisions 2–4):
///     reserved with a place of the daily limit at the admission of the representative of a group, with the frozen stop,
///     target and end and the quantity; entered by the first fit snapshot of the book after the delay; followed by the closed
///     minutes from the entry; exited by the first fit depth of the other side once its reason is known; and ended with a
///     result or with «Недостаточно данных». Every change is written against <see cref="Revision" />, so two Workers write one
///     transition once.
/// </summary>
public sealed class CandidateAttempt
{
    public required Guid Id { get; init; }

    public required Guid GroupId { get; init; }

    public required Guid IdeaId { get; init; }

    public required string ProfileVersion { get; init; }

    public required string Symbol { get; init; }

    public required EntrySide Side { get; init; }

    /// <summary>
    ///     The UTC day of the admission: the day whose limit the attempt takes a place of, for good.
    /// </summary>
    public required DateOnly UtcDay { get; init; }

    public CandidateAttemptState State { get; set; } = CandidateAttemptState.Waiting;

    public int Revision { get; set; }

    public required decimal Quantity { get; init; }

    /// <summary>
    ///     The close of the signal candle: the reference of the plan the adverse move is counted from.
    /// </summary>
    public required decimal ReferencePrice { get; init; }

    public required decimal StopPrice { get; init; }

    public required decimal TargetPrice { get; init; }

    /// <summary>
    ///     The end of the idea and of the position.
    /// </summary>
    public required DateTimeOffset Until { get; init; }

    /// <summary>
    ///     How often the pair settles funding, from its rules at the admission; null when the exchange did not say — the
    ///     settlements are then taken every eight hours UTC.
    /// </summary>
    public TimeSpan? FundingInterval { get; init; }

    public required DateTimeOffset DecidedAt { get; init; }

    /// <summary>
    ///     When the virtual entry may be asked: the decision and the delay.
    /// </summary>
    public required DateTimeOffset DueAt { get; init; }

    /// <summary>
    ///     When an attempt with no fit snapshot expires.
    /// </summary>
    public required DateTimeOffset Deadline { get; init; }

    /// <summary>
    ///     The best bid and ask and the average of the side of the entry at the decision, and the time of the exchange of that
    ///     snapshot.
    /// </summary>
    public decimal? DecisionBid { get; init; }

    public decimal? DecisionAsk { get; init; }

    public decimal? DecisionPrice { get; init; }

    public DateTimeOffset? DecisionBookAt { get; init; }

    public DateTimeOffset? EntryRequestedAt { get; set; }

    public DateTimeOffset? EntryExchangeAt { get; set; }

    public DateTimeOffset? EntryReceivedAt { get; set; }

    public decimal? EntryPrice { get; set; }

    public decimal? EntryBest { get; set; }

    /// <summary>
    ///     The open of the first minute not yet walked: the minutes before it gave no trigger.
    /// </summary>
    public DateTimeOffset? CheckedUntil { get; set; }

    public ExitReason ExitReason { get; set; }

    public bool Ambiguous { get; set; }

    /// <summary>
    ///     The close of the minute of the trigger, or the end of the position: the window of the exit is counted from it.
    /// </summary>
    public DateTimeOffset? TriggerAt { get; set; }

    public DateTimeOffset? ExitRequestedAt { get; set; }

    public DateTimeOffset? ExitExchangeAt { get; set; }

    public DateTimeOffset? ExitReceivedAt { get; set; }

    public decimal? ExitPrice { get; set; }

    public decimal? Gross { get; set; }

    public decimal? Fees { get; set; }

    public decimal? Funding { get; set; }

    public decimal? Net { get; set; }

    public decimal? NetBps { get; set; }

    public decimal? NetR { get; set; }

    /// <summary>
    ///     The reserve of extra costs of the profile on the entry notional: shown apart from the result.
    /// </summary>
    public decimal? Reserve { get; set; }

    /// <summary>
    ///     The code of the reason of the last state: why the attempt is unfilled or expired, or short of data.
    /// </summary>
    public string? ReasonCode { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>
    ///     How many snapshots of the book were asked for the entry and the exit.
    /// </summary>
    public int Requests { get; set; }

    /// <summary>
    ///     The first minute whose triggers count: the first whole minute that began at the entry or after it.
    /// </summary>
    public DateTimeOffset FirstMinute => EntryReceivedAt is { } entry ? CeilingMinute(entry) : DueAt;

    public bool Active => State is CandidateAttemptState.Waiting or CandidateAttemptState.Open;

    private static DateTimeOffset CeilingMinute(DateTimeOffset moment)
    {
        long ticks = TimeSpan.TicksPerMinute;
        long rest = moment.UtcTicks % ticks;
        return rest == 0 ? moment : new DateTimeOffset(moment.UtcTicks - rest + ticks, TimeSpan.Zero);
    }
}
