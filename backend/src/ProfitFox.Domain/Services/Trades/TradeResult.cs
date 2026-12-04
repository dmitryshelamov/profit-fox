using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Domain.Services.Trades;

/// <summary>
///     The numbers of a trade from its fills (design.md, decision 6): what the entry bought or sold, what is held now, the
///     mean prices of the entry and of the exits, the fees of the exchange, the funding paid to the account, and the outcome
///     <c>(the value of the exits − the value of the entry at its mean price) × the sign of the side − fees + funding</c>.
///     For a trade closed whole it is <c>(exit value − entry value) × sign − fees + funding</c>. With adds to the position
///     (change add-to-trade, design.md, decision 8) the mean price of what is held runs over the fills: a sale before an add
///     counts by the mean at its moment, and <see cref="EntryPrice" /> is the mean of what is held.
/// </summary>
public sealed record TradeResult(
    decimal Entered,
    decimal Held,
    decimal? EntryPrice,
    decimal? ExitPrice,
    decimal Fees,
    decimal Funding,
    decimal Result,
    bool Increased,
    TradeFill? LastExit)
{
    public static readonly TradeResult None = new TradeResult(0m, 0m, null, null, 0m, 0m, 0m, false, null);

    private const string Snapshot = "snapshot:";

    /// <summary>
    ///     The id of the entry a trade gets from the snapshot of its position when the fills of its entry do not come (review
    ///     of the application, N4); the fills of the entry, once they come, take its place.
    /// </summary>
    public static string SnapshotId(Guid tradeId)
    {
        return Snapshot + tradeId.ToString("N");
    }

    /// <summary>
    ///     Whether the fill was restored from the snapshot of the position, not told by the exchange.
    /// </summary>
    public static bool IsSnapshot(TradeFill fill)
    {
        return fill.ExecId.StartsWith(Snapshot, StringComparison.Ordinal);
    }

    /// <summary>
    ///     The fills a trade counts (review of the application, N4): the ones restored from the snapshot of the position only
    ///     while no real fill of the entry came. The outcome and the feed of events of a trade count the same ones (change
    ///     add-trade-events, design.md, decision 2).
    /// </summary>
    public static IReadOnlyList<TradeFill> Counted(IEnumerable<TradeFill> fills)
    {
        IReadOnlyList<TradeFill> all = [.. fills];
        bool real = all.Any(fill => fill.Kind == FillKind.Entry && !IsSnapshot(fill));
        return real ? [.. all.Where(fill => !IsSnapshot(fill))] : all;
    }

    /// <summary>
    ///     The numbers of a trade of <paramref name="side" /> from its fills, in the order of their time.
    /// </summary>
    public static TradeResult Of(TradeSide side, IEnumerable<TradeFill> fills)
    {
        int sign = (int)side;
        decimal entered = 0m, entryValue = 0m, exited = 0m, exitValue = 0m, fees = 0m, funding = 0m;
        // The mean price of what is held, running over the fills (change add-to-trade, design.md, decision 8): an entry or an
        // add moves it, an exit counts its result by it and leaves it as it is.
        decimal held = 0m, mean = 0m, realised = 0m;
        bool increased = false;
        TradeFill? lastExit = null;
        foreach (TradeFill fill in Counted(fills).OrderBy(fill => fill.Time).ThenBy(fill => fill.ExecId, StringComparer.Ordinal))
        {
            switch (fill.Kind)
            {
                case FillKind.Funding:
                    funding -= fill.Fee;
                    continue;
                case FillKind.Entry:
                    entered += fill.Quantity;
                    entryValue += fill.Quantity * fill.Price;
                    mean = held + fill.Quantity > 0 ? (held * mean + fill.Quantity * fill.Price) / (held + fill.Quantity) : mean;
                    held += fill.Quantity;
                    break;
                case FillKind.Exit:
                    exited += fill.Quantity;
                    exitValue += fill.Quantity * fill.Price;
                    lastExit = fill;
                    if (entered > 0)
                    {
                        realised += (fill.Price - mean) * fill.Quantity * sign;
                    }

                    held = Math.Max(0m, held - fill.Quantity);
                    break;
                case FillKind.Increase:
                    increased = true;
                    break;
            }

            fees += fill.Fee;
        }

        decimal? enteredPrice = entered > 0 ? entryValue / entered : null;
        decimal? exitPrice = exited > 0 ? exitValue / exited : null;
        // An exit told before any entry is counted by the mean of all the entries, as before the running mean.
        decimal early = Early(side, fills, enteredPrice);
        return new TradeResult(entered, Math.Max(0m, entered - exited), entered > 0 ? mean : null, exitPrice, fees, funding, realised + early - fees + funding, increased, lastExit)
        {
            EnteredPrice = enteredPrice
        };
    }

    /// <summary>
    ///     The mean price of all the entries and adds of the trade (change add-to-trade, design.md, decision 8); null while
    ///     nothing entered. <see cref="EntryPrice" /> is the mean of what is held, which a sale on a level leaves as it is.
    /// </summary>
    public decimal? EnteredPrice { get; init; }

    // The result of the exits told before the first entry, which the running mean cannot count: by the mean of all the entries.
    private static decimal Early(TradeSide side, IEnumerable<TradeFill> fills, decimal? enteredPrice)
    {
        if (enteredPrice is not { } price)
        {
            return 0m;
        }

        IReadOnlyList<TradeFill> ordered = [.. Counted(fills).OrderBy(fill => fill.Time).ThenBy(fill => fill.ExecId, StringComparer.Ordinal)];
        decimal early = 0m;
        foreach (TradeFill fill in ordered)
        {
            if (fill.Kind == FillKind.Entry)
            {
                break;
            }

            if (fill.Kind == FillKind.Exit)
            {
                early += (fill.Price - price) * fill.Quantity * (int)side;
            }
        }

        return early;
    }

    /// <summary>
    ///     The result of an open position now at <paramref name="mark" />: <c>(mark − mean entry) × held × sign</c>.
    /// </summary>
    public decimal Unrealised(TradeSide side, decimal mark)
    {
        return EntryPrice is { } entry ? (mark - entry) * Held * (int)side : 0m;
    }
}
