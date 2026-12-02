using ProfitFox.Domain.Entities.Candidates;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Execution;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Domain.Services.Candidates;

/// <summary>
///     What a check of the book and of the plan found: the reason it fails, null when it passed; whether the failure may pass
///     with a later snapshot; the virtual execution over the depth when the book allowed one.
/// </summary>
public sealed record CandidateCheck(CandidateReason? Reason, bool Transient, BookFill? Fill)
{
    public bool Passed => Reason is null;
}

/// <summary>
///     What the closed minutes of an open position told (change add-idea-candidate-shadow, design.md, decision 4): the open of
///     the first minute not walked, and the trigger — stop, target or the end — with the close of its minute, or a hole.
/// </summary>
public sealed record MinuteScan(DateTimeOffset CheckedUntil, ExitReason Reason, bool Ambiguous, DateTimeOffset? TriggerAt, bool Gap);

/// <summary>
///     The parts of the result of a virtual position: the directed difference of the two prices times the quantity, the taker
///     fees of both notionals, the signed funding, the net in USDT, in basis points of the entry notional and in R.
/// </summary>
public sealed record CandidateOutcome(decimal Gross, decimal Fees, decimal Funding, decimal Net, decimal NetBps, decimal NetR);

/// <summary>
///     The rules of the shadow selection and of the virtual execution (change add-idea-candidate-shadow, design.md, decisions
///     2–4): pure functions of a profile, a book, a plan and the minutes, so the processor only reads and writes.
/// </summary>
public static class CandidateRules
{
    private const decimal Bps = 10_000m;
    private static readonly TimeSpan OneMinute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FundingStep = TimeSpan.FromHours(8);

    /// <summary>
    ///     The representative of a group of one side (change use-live-book-in-candidate-pilot, design.md, decision 6): the
    ///     highest priority of the profile, then the higher score of the idea when it became available, then the earliest
    ///     available, then the least id of the idea.
    /// </summary>
    public static CandidateEvent Representative(IReadOnlyCollection<CandidateEvent> group)
    {
        return group.OrderBy(item => item.Priority).ThenByDescending(item => item.Score).ThenBy(item => item.AvailableAt).ThenBy(item => item.IdeaId).First();
    }

    /// <summary>
    ///     Why the book cannot be used at all: none fit — no subscription, or one not synced since its last snapshot (change
    ///     use-live-book-in-candidate-pilot, design.md, decision 1) —, or an empty or crossed book; null when it can.
    /// </summary>
    public static CandidateReason? BookProblem(OrderBookSnapshot? book)
    {
        if (book is null)
        {
            return CandidateReasons.BookUnavailable;
        }

        if (book.BestBid is not { } bid || book.BestAsk is not { } ask)
        {
            return CandidateReasons.BookEmpty;
        }

        return bid >= ask ? CandidateReasons.BookCrossed : null;
    }

    /// <summary>
    ///     The spread of the best ask and bid to their middle, in basis points.
    /// </summary>
    public static decimal SpreadBps(OrderBookSnapshot book)
    {
        decimal bid = book.BestBid!.Value;
        decimal ask = book.BestAsk!.Value;
        return (ask - bid) / ((ask + bid) / 2) * Bps;
    }

    /// <summary>
    ///     The side a virtual order of <paramref name="side" /> takes: a long buys the asks, a short sells the bids; an exit
    ///     takes the other side.
    /// </summary>
    public static IReadOnlyList<BookLevel> Taken(OrderBookSnapshot book, EntrySide side, bool exit = false)
    {
        return (side == EntrySide.Long) ^ exit ? book.Asks : book.Bids;
    }

    /// <summary>
    ///     The average price of <paramref name="quantity" /> over <paramref name="levels" /> from the best, and whether they
    ///     hold it all; with too little depth the average is that of the depth there is.
    /// </summary>
    public static BookFill Fill(IReadOnlyList<BookLevel> levels, decimal quantity)
    {
        if (levels.Count == 0 || quantity <= 0)
        {
            return new BookFill(0, levels.Count > 0 ? levels[0].Price : 0, Covered: false);
        }

        decimal left = quantity;
        decimal cost = 0;
        decimal taken = 0;
        foreach (BookLevel level in levels)
        {
            decimal part = Math.Min(left, level.Size);
            cost += part * level.Price;
            taken += part;
            left -= part;
            if (left <= 0)
            {
                break;
            }
        }

        return new BookFill(taken > 0 ? cost / taken : 0, levels[0].Price, Covered: left <= 0);
    }

    /// <summary>
    ///     The quantity of the notional at <paramref name="price" /> rounded down to the step of the pair; null when it is under
    ///     the least quantity or the least value of an order.
    /// </summary>
    public static decimal? Quantity(PairRules rules, decimal notional, decimal price)
    {
        if (price <= 0 || rules.QuantityStep <= 0)
        {
            return null;
        }

        decimal quantity = Math.Floor(notional / price / rules.QuantityStep) * rules.QuantityStep;
        return quantity <= 0 || quantity < rules.MinQuantity || quantity * price < rules.MinNotional ? null : quantity;
    }

    /// <summary>
    ///     The check of the admission and of the entry (design.md, decision 3) for <paramref name="quantity" /> of a plan of
    ///     <paramref name="side" /> with its reference, stop and target: a fit book with a spread under the limit, the depth
    ///     of the side of the execution for the whole quantity with the slippage from its best level under the limit, the price
    ///     between the stop and the target, the move against the side from the reference under the limit, and the result at the
    ///     target after the fees on both sides and the reserve at least the least ratio to the risk at the stop. A book not fit,
    ///     empty or crossed and a wide spread may pass later; the rest end the attempt.
    /// </summary>
    public static CandidateCheck Check(CandidateProfile profile, OrderBookSnapshot? book, EntrySide side, decimal quantity, decimal reference, decimal stop, decimal target)
    {
        if (BookProblem(book) is { } problem)
        {
            return new CandidateCheck(problem, Transient: true, null);
        }

        if (SpreadBps(book!) > profile.MaxSpreadBps)
        {
            return new CandidateCheck(CandidateReasons.Spread, Transient: true, null);
        }

        BookFill fill = Fill(Taken(book!, side), quantity);
        if (!fill.Covered)
        {
            return new CandidateCheck(CandidateReasons.Depth, Transient: false, fill);
        }

        if (Math.Abs(fill.Average - fill.Best) / fill.Best * Bps > profile.MaxSlippageBps)
        {
            return new CandidateCheck(CandidateReasons.Slippage, Transient: false, fill);
        }

        decimal direction = Direction(side);
        if ((fill.Average - stop) * direction <= 0)
        {
            return new CandidateCheck(CandidateReasons.PastStop, Transient: false, fill);
        }

        if ((target - fill.Average) * direction <= 0)
        {
            return new CandidateCheck(CandidateReasons.PastTarget, Transient: false, fill);
        }

        if ((fill.Average - reference) * direction / reference * Bps > profile.MaxAdverseBps)
        {
            return new CandidateCheck(CandidateReasons.Adverse, Transient: false, fill);
        }

        return RewardRisk(profile, quantity, fill.Average, stop, target) < profile.MinRewardRisk
            ? new CandidateCheck(CandidateReasons.RewardRisk, Transient: false, fill)
            : new CandidateCheck(null, Transient: false, fill);
    }

    /// <summary>
    ///     The ratio of the net result at the target — after the taker fee on both notionals and the reserve in basis points of
    ///     the entry notional — to the risk at the stop, <c>quantity × |entry − stop|</c>.
    /// </summary>
    public static decimal RewardRisk(CandidateProfile profile, decimal quantity, decimal entry, decimal stop, decimal target)
    {
        decimal risk = quantity * Math.Abs(entry - stop);
        if (risk <= 0)
        {
            return 0;
        }

        decimal reward = quantity * Math.Abs(target - entry)
                         - profile.TakerFee * quantity * (entry + target)
                         - profile.ExtraCostBps / Bps * quantity * entry;
        return reward / risk;
    }

    /// <summary>
    ///     The level a public trade at <paramref name="price" /> reached (change use-live-book-in-candidate-pilot, design.md,
    ///     decision 3): for a long the stop at or below it and the target at or above it, for a short the other way, as the
    ///     stop and the target of a real trade go off by the last price; none between them.
    /// </summary>
    public static ExitReason Trigger(EntrySide side, decimal stop, decimal target, decimal price)
    {
        bool stopped = side == EntrySide.Long ? price <= stop : price >= stop;
        bool reached = side == EntrySide.Long ? price >= target : price <= target;
        return stopped ? ExitReason.Stop : reached ? ExitReason.Target : ExitReason.None;
    }

    /// <summary>
    ///     Walks the closed minutes of an open position from <paramref name="from" /> (design.md, decision 4): the minutes that
    ///     began at the first whole minute of the entry or later, up to the end of the position. A minute that touched both
    ///     levels exits by the stop and is ambiguous; the end with no earlier trigger exits by time. A minute with no candle
    ///     that <paramref name="coverage" /> — what the service says it covers — holds had no trades and can trigger nothing;
    ///     one it does not hold, or any when the service does not say, is a hole before a later minute: it could change the
    ///     reason. The minutes after the last one told and not covered are not known yet.
    /// </summary>
    public static MinuteScan Scan(EntrySide side, decimal stop, decimal target, DateTimeOffset until, DateTimeOffset from, IEnumerable<ClosedCandle> minutes, IReadOnlyList<TimeRange>? coverage = null)
    {
        DateTimeOffset expected = from;
        foreach (ClosedCandle minute in minutes.Where(minute => minute.OpenTime >= from && minute.OpenTime < until).OrderBy(minute => minute.OpenTime))
        {
            if (minute.OpenTime < expected)
            {
                continue;
            }

            if (minute.OpenTime > expected)
            {
                if (!Covered(coverage, expected, minute.OpenTime))
                {
                    return new MinuteScan(expected, ExitReason.None, false, null, Gap: true);
                }

                expected = minute.OpenTime;
            }

            bool stopped = side == EntrySide.Long ? minute.Low <= stop : minute.High >= stop;
            bool reached = side == EntrySide.Long ? minute.High >= target : minute.Low <= target;
            DateTimeOffset close = minute.OpenTime + OneMinute;
            if (stopped || reached)
            {
                return new MinuteScan(close, stopped ? ExitReason.Stop : ExitReason.Target, stopped && reached, close, Gap: false);
            }

            expected = close;
        }

        // Quiet minutes at the end the service covers: on to where its cover ends, at most to the end.
        while (expected < until && Covered(coverage, expected, expected + OneMinute))
        {
            expected += OneMinute;
        }

        return expected >= until
            ? new MinuteScan(until, ExitReason.Time, false, until, Gap: false)
            : new MinuteScan(expected, ExitReason.None, false, null, Gap: false);
    }

    private static bool Covered(IReadOnlyList<TimeRange>? coverage, DateTimeOffset from, DateTimeOffset until)
    {
        return coverage is not null && coverage.Any(range => range.Contains(from, until));
    }

    /// <summary>
    ///     Whether the payments cover the time of the position: every settlement of the pair — at a multiple of its
    ///     <paramref name="interval" /> from midnight UTC, eight hours when it is not known — after the entry and not after the
    ///     exit has a payment.
    /// </summary>
    public static bool FundingComplete(DateTimeOffset entry, DateTimeOffset exit, IEnumerable<FundingPayment> payments, TimeSpan? interval = null)
    {
        HashSet<DateTimeOffset> told = [.. payments.Select(payment => payment.Time.ToUniversalTime())];
        long step = (interval is { } known && known > TimeSpan.Zero ? known : FundingStep).Ticks;
        for (long ticks = (entry.UtcTicks / step + 1) * step; ticks <= exit.UtcTicks; ticks += step)
        {
            if (!told.Contains(new DateTimeOffset(ticks, TimeSpan.Zero)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    ///     The result of a virtual position (design.md, decision 4): the directed difference of the prices of the two virtual
    ///     executions times the quantity, less the taker fees on both notionals, with the payments after the entry and not
    ///     after the exit — a long pays a positive rate — on the entry notional. The spread and the slippage over the visible
    ///     depth are in the prices already; R is the net over <c>quantity × |entry − stop|</c>.
    /// </summary>
    public static CandidateOutcome Outcome(CandidateProfile profile, EntrySide side, decimal quantity, decimal entry, decimal exit, decimal stop, DateTimeOffset entryAt, DateTimeOffset exitAt, IEnumerable<FundingPayment> payments)
    {
        decimal direction = Direction(side);
        decimal notional = quantity * entry;
        decimal gross = direction * (exit - entry) * quantity;
        decimal fees = profile.TakerFee * (notional + quantity * exit);
        decimal funding = -direction * payments.Where(payment => payment.Time > entryAt && payment.Time <= exitAt).Sum(payment => payment.Rate) * notional;
        decimal net = gross - fees + funding;
        decimal risk = quantity * Math.Abs(entry - stop);
        return new CandidateOutcome(gross, fees, funding, net, notional > 0 ? net / notional * Bps : 0, risk > 0 ? net / risk : 0);
    }

    private static decimal Direction(EntrySide side)
    {
        return side == EntrySide.Long ? 1 : -1;
    }
}
