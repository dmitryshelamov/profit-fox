using ProfitFox.Domain.Entities.Candidates.Enums;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Domain.Entities.Candidates;

/// <summary>
///     A virtual attempt of the pilot and its virtual position (change add-idea-candidate-shadow, design.md, decisions 2–4):
///     reserved with a place of the daily limit at the admission of the representative of a group, with the frozen stop,
///     target and end and the quantity; entered by the first fit live book after the delay; followed by the public trades of
///     the pair from the entry, the closed minutes checking where the trades were not seen (change
///     use-live-book-in-candidate-pilot, design.md, decisions 3 and 4); exited by the first fit depth of the other side once
///     its reason is known; and ended with a result or with «Недостаточно данных». The books of the decision, the entry and
///     the exit are kept with it. Every change is written against <see cref="Revision" />, so two Workers write one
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

    /// <summary>
    ///     The book of the decision, at most the depth of the profile a side.
    /// </summary>
    public OrderBookSnapshot? DecisionBook { get; init; }

    public DateTimeOffset? EntryRequestedAt { get; set; }

    public DateTimeOffset? EntryExchangeAt { get; set; }

    public DateTimeOffset? EntryReceivedAt { get; set; }

    public decimal? EntryPrice { get; set; }

    public decimal? EntryBest { get; set; }

    /// <summary>
    ///     The book of the entry, or of the price that left the attempt unfilled.
    /// </summary>
    public OrderBookSnapshot? EntryBook { get; set; }

    /// <summary>
    ///     Up to when the closed minutes of the position were found to touch no level where the trades were not seen: up to
    ///     the minute of the trigger once the exit is priced. Before change use-live-book-in-candidate-pilot, the open of the
    ///     first minute not yet walked.
    /// </summary>
    public DateTimeOffset? CheckedUntil { get; set; }

    /// <summary>
    ///     Up to when the public trades of the pair were seen without a break from the entry (change
    ///     use-live-book-in-candidate-pilot, design.md, decision 4): a break leaves it in place until the closed minutes of the
    ///     break are checked.
    /// </summary>
    public DateTimeOffset? WatchedUntil { get; set; }

    public ExitReason ExitReason { get; set; }

    /// <summary>
    ///     Whether the minute of the trigger touched both levels: set only before change use-live-book-in-candidate-pilot; the
    ///     trades tell which level was first.
    /// </summary>
    public bool Ambiguous { get; set; }

    /// <summary>
    ///     When the exchange made the trade at the stop or the target, or the end of the position: the window of the exit is
    ///     counted from it. Before change use-live-book-in-candidate-pilot, the close of the minute of the trigger.
    /// </summary>
    public DateTimeOffset? TriggerAt { get; set; }

    /// <summary>
    ///     The price of the trade at the stop or the target; null for the end.
    /// </summary>
    public decimal? TriggerPrice { get; set; }

    public DateTimeOffset? ExitRequestedAt { get; set; }

    public DateTimeOffset? ExitExchangeAt { get; set; }

    public DateTimeOffset? ExitReceivedAt { get; set; }

    public decimal? ExitPrice { get; set; }

    /// <summary>
    ///     The book the exit was priced by.
    /// </summary>
    public OrderBookSnapshot? ExitBook { get; set; }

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
    ///     How many times the book was read for the entry and the exit.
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
