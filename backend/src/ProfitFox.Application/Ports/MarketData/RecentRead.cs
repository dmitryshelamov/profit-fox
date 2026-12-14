namespace ProfitFox.Application.Ports.MarketData;

/// <summary>
///     What a read of recent history gave (change add-ideas-and-market, design.md, decision 4): the items, oldest first, or
///     <see cref="Loading" /> — the service is still loading the history of the pair, and the read is to be asked again later.
///     A read of the last <c>N</c> candles of a share (change add-moex-shares, design.md, decision 11) tells in
///     <see cref="Missing" /> how many of them its history or its calendar does not hold at the start of the window: the
///     windows the calendar does not have before it and the earliest windows the service does not cover. More than none
///     says the history ends in this read. A window not covered at the fresh edge or in the middle gives no candle and is
///     not counted.
/// </summary>
public sealed record RecentRead<T>(bool Loading, IReadOnlyList<T> Items)
{
    public int Missing { get; init; }

    /// <summary>
    ///     What the service says it covers in the window read (its «covered»): a time covered with no candle had no trades,
    ///     one not covered is not known. Null when an answer does not say (change add-idea-candidate-shadow, review finding 4).
    /// </summary>
    public IReadOnlyList<Domain.ValueObjects.MarketData.TimeRange>? Coverage { get; init; }

    public static RecentRead<T> StillLoading { get; } = new RecentRead<T>(Loading: true, []);
}
