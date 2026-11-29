namespace ProfitFox.Application.Ports.MarketData;

/// <summary>
///     What a read of recent history gave (change add-ideas-and-market, design.md, decision 4): the items, oldest first, or
///     <see cref="Loading" /> — the service is still loading the history of the pair, and the read is to be asked again later.
///     A read of the last <c>N</c> candles of a share (change add-moex-shares, design.md, decision 11) tells in
///     <see cref="Missing" /> how many of them its history or its calendar does not hold.
/// </summary>
public sealed record RecentRead<T>(bool Loading, IReadOnlyList<T> Items)
{
    public int Missing { get; init; }

    public static RecentRead<T> StillLoading { get; } = new RecentRead<T>(Loading: true, []);
}
