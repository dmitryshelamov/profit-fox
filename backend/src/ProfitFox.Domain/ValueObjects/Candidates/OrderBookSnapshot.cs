namespace ProfitFox.Domain.ValueObjects.Candidates;

/// <summary>
///     A level of a side of the book: its price and the quantity there.
/// </summary>
public sealed record BookLevel(decimal Price, decimal Size);

/// <summary>
///     A public snapshot of the book of a pair (change add-idea-candidate-shadow, design.md, decision 3): the bids from the
///     best down, the asks from the best up, the time of the exchange, when the request began and when its answer came by the
///     clock of the process, and the time of the server of the exchange when it answered — null when the answer does not
///     say. The age of the book is counted on the clock of the exchange, so a clock of the host that runs fast or slow does
///     not make every book stale or a stale one fresh.
/// </summary>
public sealed record OrderBookSnapshot(
    string Symbol,
    IReadOnlyList<BookLevel> Bids,
    IReadOnlyList<BookLevel> Asks,
    DateTimeOffset ExchangeAt,
    DateTimeOffset RequestedAt,
    DateTimeOffset ReceivedAt,
    DateTimeOffset? ServerAt = null)
{
    /// <summary>
    ///     How old the book was when the exchange answered, by its own clock; zero when it does not tell its time.
    /// </summary>
    public TimeSpan Age => ServerAt is { } server && server > ExchangeAt ? server - ExchangeAt : TimeSpan.Zero;

    /// <summary>
    ///     How long the request took by the clock of the process.
    /// </summary>
    public TimeSpan RoundTrip => ReceivedAt - RequestedAt;

    public decimal? BestBid => Bids.Count > 0 ? Bids[0].Price : null;

    public decimal? BestAsk => Asks.Count > 0 ? Asks[0].Price : null;
}

/// <summary>
///     The virtual execution of a quantity over the visible depth of one side: the average price, the best price of that side
///     and whether the depth covered the whole quantity.
/// </summary>
public sealed record BookFill(decimal Average, decimal Best, bool Covered);
