using ProfitFox.Domain.Entities.Backtests;
using ProfitFox.Domain.Services.Runs;
using ProfitFox.Domain.ValueObjects.Runs.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Domain.ValueObjects.Backtests;

/// <summary>
///     What a set of a backtest is computed on (change add-strategy-backtest, design.md, decision 4): history from
///     <see cref="Start" /> to <see cref="End" />, the end not included, the timeframe of its candles, the costs, and the
///     seed of the draw of random entries. The time of an order comes from its step, not from a plan: an order is in the
///     history when its moment is not before the start and its moment plus its time not after the end; a random entry by
///     the same rule with the time of its candle. A block is a week and an order has 20 random entries unless a test gives
///     others.
/// </summary>
public sealed record BacktestDesign(DateTimeOffset Start, DateTimeOffset End, TimeSpan Timeframe, string Seed, TradeCosts Costs)
{
    public TimeBlock Block { get; init; } = TimeBlock.Week;

    public int Randoms { get; init; } = Backtest.Randoms;

    /// <summary>
    ///     Where the orders become trades (change add-moex-shares, design.md, decisions 4, 5 and 10): the trading time of the
    ///     exchange of the run and whether the instrument may be shorted. Bybit, round the clock, unless the run is of shares.
    /// </summary>
    public TradeVenue Venue { get; init; } = TradeVenue.Bybit;

    public TimeSpan BlockLength => Block == TimeBlock.Day ? TimeSpan.FromDays(1) : TimeSpan.FromDays(7);

    /// <summary>
    ///     Whether a trade from <paramref name="moment" /> with the time <paramref name="after" /> is in the history; a
    ///     missing time counts as none, and the trade is then refused by its plan.
    /// </summary>
    public bool Fits(DateTimeOffset moment, TimeSpan? after)
    {
        if (Venue.Calendar.AlwaysOpen)
        {
            return moment >= Start && moment + (after ?? TimeSpan.Zero) <= End;
        }

        // The time of a share ends in its trading time; one through a day without a schedule has no end and is left to the
        // trade, which is left out on coverage.
        return moment >= Start && (Venue.End(moment, after ?? TimeSpan.Zero) is not { } end || end <= End);
    }

    /// <summary>
    ///     The minutes the trades of a block can touch: from the block (or the start) to its end plus
    ///     <paramref name="longest" />, never past the end.
    /// </summary>
    public (DateTimeOffset From, DateTimeOffset To) Span(long block, TimeSpan longest)
    {
        DateTimeOffset start = Blocks.Start(block, Block);
        DateTimeOffset from = start > Start ? start : Start;
        DateTimeOffset end = Venue.Calendar.AlwaysOpen ? start + BlockLength + longest : Venue.PathEnd(start + BlockLength, longest) ?? End;
        return (from, end < End ? end : End);
    }
}
