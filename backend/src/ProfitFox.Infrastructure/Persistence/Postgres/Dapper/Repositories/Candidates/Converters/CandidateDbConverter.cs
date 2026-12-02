using ProfitFox.Domain.Entities.Candidates;
using ProfitFox.Domain.Entities.Candidates.Enums;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Candidates.Contracts;

namespace ProfitFox.Infrastructure.Persistence.Postgres.Dapper.Repositories.Candidates.Converters;

/// <summary>
///     The events and attempts of the pilot and their rows: the side, the decision, the state and the reason of the exit as
///     lowercase words, the UTC day as a date, the books of the moments as jsonb.
/// </summary>
internal static class CandidateDbConverter
{
    public static CandidateEvent ToDomain(CandidateEventDb row)
    {
        return new CandidateEvent
        {
            IdeaId = row.IdeaId,
            ProfileVersion = row.ProfileVersion,
            Symbol = row.Symbol,
            Side = SideOf(row.Side),
            StrategyId = row.StrategyId,
            StrategyVersion = row.StrategyVersion,
            Timeframe = row.Timeframe,
            Moment = row.Moment,
            AvailableAt = row.AvailableAt,
            Score = row.Score,
            Priority = row.Priority,
            Decision = Enum.Parse<CandidateDecision>(row.Decision, ignoreCase: true),
            ReasonCode = row.ReasonCode,
            GroupId = row.GroupId,
            RepresentativeId = row.RepresentativeId,
            AttemptId = row.AttemptId,
            DecidedAt = row.DecidedAt
        };
    }

    public static CandidateAttempt ToDomain(CandidateAttemptDb row)
    {
        return new CandidateAttempt
        {
            Id = row.Id,
            GroupId = row.GroupId,
            IdeaId = row.IdeaId,
            ProfileVersion = row.ProfileVersion,
            Symbol = row.Symbol,
            Side = SideOf(row.Side),
            UtcDay = DateOnly.FromDateTime(row.UtcDay),
            State = Enum.Parse<CandidateAttemptState>(row.State, ignoreCase: true),
            Revision = row.Revision,
            Quantity = row.Quantity,
            ReferencePrice = row.ReferencePrice,
            StopPrice = row.StopPrice,
            TargetPrice = row.TargetPrice,
            Until = row.Until,
            FundingInterval = row.FundingIntervalMinutes is { } minutes ? TimeSpan.FromMinutes(minutes) : null,
            DecidedAt = row.DecidedAt,
            DueAt = row.DueAt,
            Deadline = row.Deadline,
            DecisionBid = row.DecisionBid,
            DecisionAsk = row.DecisionAsk,
            DecisionPrice = row.DecisionPrice,
            DecisionBookAt = row.DecisionBookAt,
            DecisionBook = CandidateBookJson.Read(row.DecisionBook, row.Symbol),
            EntryRequestedAt = row.EntryRequestedAt,
            EntryExchangeAt = row.EntryExchangeAt,
            EntryReceivedAt = row.EntryReceivedAt,
            EntryPrice = row.EntryPrice,
            EntryBest = row.EntryBest,
            EntryBook = CandidateBookJson.Read(row.EntryBook, row.Symbol),
            CheckedUntil = row.CheckedUntil,
            WatchedUntil = row.WatchedUntil,
            ExitReason = row.ExitReason is null ? ExitReason.None : Enum.Parse<ExitReason>(row.ExitReason, ignoreCase: true),
            Ambiguous = row.Ambiguous,
            TriggerAt = row.TriggerAt,
            TriggerPrice = row.TriggerPrice,
            ExitRequestedAt = row.ExitRequestedAt,
            ExitExchangeAt = row.ExitExchangeAt,
            ExitReceivedAt = row.ExitReceivedAt,
            ExitPrice = row.ExitPrice,
            ExitBook = CandidateBookJson.Read(row.ExitBook, row.Symbol),
            Gross = row.Gross,
            Fees = row.Fees,
            Funding = row.Funding,
            Net = row.Net,
            NetBps = row.NetBps,
            NetR = row.NetR,
            Reserve = row.Reserve,
            ReasonCode = row.ReasonCode,
            FinishedAt = row.FinishedAt,
            Requests = row.Requests
        };
    }

    public static object Parameters(CandidateAttempt attempt)
    {
        return new
        {
            attempt.Id,
            attempt.GroupId,
            attempt.IdeaId,
            attempt.ProfileVersion,
            attempt.Symbol,
            Side = Side(attempt.Side),
            UtcDay = attempt.UtcDay.ToDateTime(TimeOnly.MinValue),
            State = State(attempt.State),
            attempt.Revision,
            attempt.Quantity,
            attempt.ReferencePrice,
            attempt.StopPrice,
            attempt.TargetPrice,
            attempt.Until,
            FundingIntervalMinutes = attempt.FundingInterval is { } interval ? (int?)interval.TotalMinutes : null,
            attempt.DecidedAt,
            attempt.DueAt,
            attempt.Deadline,
            attempt.DecisionBid,
            attempt.DecisionAsk,
            attempt.DecisionPrice,
            attempt.DecisionBookAt,
            DecisionBook = CandidateBookJson.Write(attempt.DecisionBook),
            attempt.EntryRequestedAt,
            attempt.EntryExchangeAt,
            attempt.EntryReceivedAt,
            attempt.EntryPrice,
            attempt.EntryBest,
            EntryBook = CandidateBookJson.Write(attempt.EntryBook),
            attempt.CheckedUntil,
            attempt.WatchedUntil,
            ExitReason = attempt.ExitReason == ExitReason.None ? null : attempt.ExitReason.ToString().ToLowerInvariant(),
            attempt.Ambiguous,
            attempt.TriggerAt,
            attempt.TriggerPrice,
            attempt.ExitRequestedAt,
            attempt.ExitExchangeAt,
            attempt.ExitReceivedAt,
            attempt.ExitPrice,
            ExitBook = CandidateBookJson.Write(attempt.ExitBook),
            attempt.Gross,
            attempt.Fees,
            attempt.Funding,
            attempt.Net,
            attempt.NetBps,
            attempt.NetR,
            attempt.Reserve,
            attempt.ReasonCode,
            attempt.FinishedAt,
            attempt.Requests
        };
    }

    public static string Side(EntrySide side)
    {
        return side == EntrySide.Long ? "long" : "short";
    }

    public static string State(CandidateAttemptState state)
    {
        return state.ToString().ToLowerInvariant();
    }

    public static string Decision(CandidateDecision decision)
    {
        return decision.ToString().ToLowerInvariant();
    }

    private static EntrySide SideOf(string side)
    {
        return side == "long" ? EntrySide.Long : EntrySide.Short;
    }
}
