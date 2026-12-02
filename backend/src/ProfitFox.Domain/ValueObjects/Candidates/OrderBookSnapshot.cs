namespace ProfitFox.Domain.ValueObjects.Candidates;

/// <summary>
///     A level of a side of the book: its price and the quantity there.
/// </summary>
public sealed record BookLevel(decimal Price, decimal Size);

/// <summary>
///     A public snapshot of the book of a pair (change add-idea-candidate-shadow, design.md, decision 3): the bids from the
///     best down, the asks from the best up, the time of the exchange, when the request began and when its answer came.
/// </summary>
public sealed record OrderBookSnapshot(
    string Symbol,
    IReadOnlyList<BookLevel> Bids,
    IReadOnlyList<BookLevel> Asks,
    DateTimeOffset ExchangeAt,
    DateTimeOffset RequestedAt,
    DateTimeOffset ReceivedAt)
{
    public decimal? BestBid => Bids.Count > 0 ? Bids[0].Price : null;

    public decimal? BestAsk => Asks.Count > 0 ? Asks[0].Price : null;
}

/// <summary>
///     The virtual execution of a quantity over the visible depth of one side: the average price, the best price of that side
///     and whether the depth covered the whole quantity.
/// </summary>
public sealed record BookFill(decimal Average, decimal Best, bool Covered);
