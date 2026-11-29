using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Domain.ValueObjects.Positions;

/// <summary>
///     The outcome of a cycle (spec strategy-position «Результат цикла», «Доля цикла по входам»): its status, side and
///     fills, the number of entries, the largest money put in, how it closed, whether the order of fills in a minute was
///     ambiguous, and the result before costs, the costs and the result after them as fractions of the largest money put
///     in; <see cref="NetAmount" /> is that result in USDT. <see cref="R" /> is given only to a cycle of one entry with a
///     stop. An <see cref="Open" /> cycle did not close by the end of the computed history: its numbers are an estimate at
///     the last close, without the fee of an exit. A cycle left out has only its status and side.
/// </summary>
public sealed record CycleOutcome(
    TradeStatus Status,
    EntrySide Side,
    IReadOnlyList<CycleFill> Fills,
    int Entries,
    double MaxInvested,
    CycleExit ExitReason,
    bool Ambiguous,
    double? Gross,
    double? Fees,
    double? Slippage,
    double? Funding,
    double? Net,
    double? NetAmount,
    double? R,
    bool Open)
{
    /// <summary>
    ///     The fee of the nights of a short of a share as a fraction (change add-moex-shares, spec trade-plan-outcome
    ///     «Издержки сделки по акции»), already in <see cref="Net" />; null for a long and for a rate of zero.
    /// </summary>
    public double? Carry { get; init; }

    public static CycleOutcome Excluded(TradeStatus status, EntrySide side)
    {
        return new CycleOutcome(status, side, [], 0, 0, CycleExit.None, Ambiguous: false, null, null, null, null, null, null, null, Open: false);
    }

    /// <summary>
    ///     The cycle as the trade of a plan (spec trade-plan-outcome): the entry is its first fill, the exit its last. This
    ///     is what the bench, its journal and its report read.
    /// </summary>
    public TradeOutcome ToTrade()
    {
        if (Status != TradeStatus.Ok)
        {
            return TradeOutcome.Excluded(Status);
        }

        CycleFill entry = Fills[0];
        CycleFill exit = Fills[^1];
        return new TradeOutcome(
            Status,
            ExitReason switch
            {
                CycleExit.Stop => Trades.Enums.ExitReason.Stop,
                CycleExit.Target => Trades.Enums.ExitReason.Target,
                CycleExit.Time => Trades.Enums.ExitReason.Time,
                _ => throw new InvalidOperationException($"A trade of a plan does not end by {ExitReason}.")
            },
            Ambiguous,
            entry.Moment,
            exit.Moment,
            entry.Price,
            exit.Price,
            Gross,
            Fees,
            Slippage,
            Funding,
            Net,
            R) { Carry = Carry };
    }
}
