using ProfitFox.Application.Queries.Candidates;
using ProfitFox.Domain.Entities.Candidates;
using ProfitFox.Domain.Entities.Candidates.Enums;
using ProfitFox.Domain.ValueObjects.Candidates;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Lists;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Presentation.Contracts.Candidates.Converters;

/// <summary>
///     The journal and the summary of candidates as the API tells them: words in lowercase, times in milliseconds, the reasons
///     with their texts, a missing result as none, the books of the moments level by level.
/// </summary>
public static class CandidateResponses
{
    public static CandidatePageResponse Of(ListPage<CandidateRow> page)
    {
        return new CandidatePageResponse([.. page.Items.Select(Of)], page.Total, page.Page, page.PageSize);
    }

    public static CandidateResponse Of(CandidateRow row)
    {
        CandidateEvent item = row.Event;
        // The attempt of the group is that of its representative: a duplicate or a late idea points to the representative and
        // shows no result of its own.
        CandidateAttempt? attempt = item.Decision == CandidateDecision.Admitted ? row.Attempt : null;
        return new CandidateResponse(
            item.IdeaId,
            item.Symbol,
            item.StrategyId,
            row.StrategyName,
            item.StrategyVersion,
            item.Timeframe,
            Side(item.Side),
            item.Moment.ToUnixTimeMilliseconds(),
            item.AvailableAt.ToUnixTimeMilliseconds(),
            item.Score,
            item.ProfileVersion,
            item.Decision.ToString().ToLowerInvariant(),
            item.ReasonCode,
            item.ReasonCode is { } code ? CandidateReasons.Of(code).Text : null,
            item.DecidedAt?.ToUnixTimeMilliseconds(),
            item.RepresentativeId,
            row.Related,
            State(item, attempt),
            attempt is null ? null : Of(attempt));
    }

    public static CandidateAttemptResponse Of(CandidateAttempt attempt)
    {
        return new CandidateAttemptResponse(
            attempt.Id,
            attempt.State.ToString().ToLowerInvariant(),
            attempt.ReasonCode,
            attempt.ReasonCode is { } code ? CandidateReasons.Of(code).Text : null,
            attempt.State == CandidateAttemptState.Open && attempt.TriggerAt is not null,
            attempt.Quantity,
            attempt.ReferencePrice,
            attempt.StopPrice,
            attempt.TargetPrice,
            attempt.Until.ToUnixTimeMilliseconds(),
            attempt.DecidedAt.ToUnixTimeMilliseconds(),
            attempt.DueAt.ToUnixTimeMilliseconds(),
            attempt.Deadline.ToUnixTimeMilliseconds(),
            attempt.DecisionBid,
            attempt.DecisionAsk,
            attempt.DecisionPrice,
            attempt.DecisionBookAt?.ToUnixTimeMilliseconds(),
            attempt.EntryRequestedAt?.ToUnixTimeMilliseconds(),
            attempt.EntryExchangeAt?.ToUnixTimeMilliseconds(),
            attempt.EntryReceivedAt?.ToUnixTimeMilliseconds(),
            attempt.EntryPrice,
            attempt.EntryBest,
            attempt.ExitReason == ExitReason.None ? null : attempt.ExitReason.ToString().ToLowerInvariant(),
            attempt.Ambiguous,
            attempt.TriggerAt?.ToUnixTimeMilliseconds(),
            attempt.TriggerPrice,
            attempt.WatchedUntil?.ToUnixTimeMilliseconds(),
            attempt.ExitRequestedAt?.ToUnixTimeMilliseconds(),
            attempt.ExitExchangeAt?.ToUnixTimeMilliseconds(),
            attempt.ExitReceivedAt?.ToUnixTimeMilliseconds(),
            attempt.ExitPrice,
            attempt.Gross,
            attempt.Fees,
            attempt.Funding,
            attempt.Net,
            attempt.NetBps,
            attempt.NetR,
            attempt.Reserve,
            attempt.FinishedAt?.ToUnixTimeMilliseconds(),
            attempt.Requests,
            Of(attempt.DecisionBook),
            Of(attempt.EntryBook),
            Of(attempt.ExitBook));
    }

    public static CandidateBookResponse? Of(OrderBookSnapshot? book)
    {
        return book is null
            ? null
            : new CandidateBookResponse(
                book.ExchangeAt.ToUnixTimeMilliseconds(),
                book.ReceivedAt.ToUnixTimeMilliseconds(),
                [.. book.Bids.Select(level => new CandidateBookLevelResponse(level.Price, level.Size))],
                [.. book.Asks.Select(level => new CandidateBookLevelResponse(level.Price, level.Size))]);
    }

    public static CandidateSummaryResponse Of(CandidateSummaryInternal summary)
    {
        CandidatePilotState pilot = summary.Pilot;
        return new CandidateSummaryResponse(
            new CandidatePilotResponse(pilot.Enabled, pilot.Live, pilot.Worker, pilot.Version, pilot.ReportedAt?.ToUnixTimeMilliseconds()),
            summary.Versions,
            Of(summary.Summary.Funnel),
            [.. summary.Summary.Versions.Select(row => new CandidateVersionResponse(row.Version, Of(row.Funnel)))],
            [.. summary.Summary.Rows.Select(row => new CandidateComboResponse(row.StrategyId, row.StrategyName, row.StrategyVersion, row.Timeframe, Side(row.Side), Of(row.Funnel)))],
            [.. summary.Summary.Reasons.Select(row => new CandidateReasonResponse(row.Code, CandidateReasons.Of(row.Code).Text, row.Count))]);
    }

    public static CandidateFunnelResponse Of(CandidateFunnel funnel)
    {
        return new CandidateFunnelResponse(
            funnel.Ideas,
            funnel.Groups,
            funnel.Pending,
            funnel.Admitted,
            funnel.Skipped,
            funnel.Duplicates,
            funnel.Conflicts,
            funnel.Late,
            funnel.Waiting,
            funnel.Filled,
            funnel.Unfilled,
            funnel.Expired,
            funnel.Open,
            funnel.Closed,
            funnel.Insufficient,
            funnel.Wins,
            funnel.Admitted > 0 ? (double)funnel.Filled / funnel.Admitted : null,
            funnel.SumNet,
            funnel.MeanNet,
            funnel.MeanNetBps,
            funnel.MeanNetR,
            funnel.SumNetAfterReserve);
    }

    /// <summary>
    ///     The state of a row: its decision until it is admitted, then the state of its attempt.
    /// </summary>
    public static string State(CandidateEvent item, CandidateAttempt? attempt)
    {
        return item.Decision switch
        {
            CandidateDecision.Pending => "pending",
            CandidateDecision.Admitted when attempt is not null => attempt.State switch
            {
                CandidateAttemptState.Waiting => "waiting",
                CandidateAttemptState.Open => "open",
                CandidateAttemptState.Closed => "closed",
                CandidateAttemptState.Insufficient => "insufficient",
                _ => "unfilled"
            },
            _ => "rejected"
        };
    }

    private static string Side(EntrySide side)
    {
        return side == EntrySide.Long ? "long" : "short";
    }
}
