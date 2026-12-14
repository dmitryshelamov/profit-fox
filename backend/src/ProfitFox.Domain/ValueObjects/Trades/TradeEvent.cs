using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Domain.ValueObjects.Trades;

/// <summary>
///     An event of the feed of a trade (change add-trade-events, design.md, decision 2) at its moment: of the click the amount,
///     the leverage and the price of the click; of an order the order as it is now; of a fill the fill and whether it was
///     restored from the snapshot of the position; of a payment of funding what the account got — below nought paid; of the
///     close its reason; of the cancel of the trade its reason in words.
/// </summary>
public sealed record TradeEvent(DateTimeOffset At, TradeEventKind Kind)
{
    public decimal? Amount { get; init; }

    public int? Leverage { get; init; }

    public decimal? Price { get; init; }

    public TradeOrder? Order { get; init; }

    public TradeFill? Fill { get; init; }

    public bool Snapshot { get; init; }

    public decimal? Funding { get; init; }

    public TradeCloseReason? CloseReason { get; init; }

    public string? Reason { get; init; }
}

/// <summary>
///     The feed of a trade, oldest first, with the fees of its fills and the funding paid to the account over it — counted as
///     the outcome of the trade counts them (spec idea-trades «Итоги ленты событий»).
/// </summary>
public sealed record TradeEventFeed(IReadOnlyList<TradeEvent> Events, decimal Fees, decimal Funding);
