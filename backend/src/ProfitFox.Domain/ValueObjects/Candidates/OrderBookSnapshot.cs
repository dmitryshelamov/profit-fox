namespace ProfitFox.Domain.ValueObjects.Candidates;

/// <summary>
///     A level of a side of the book: its price and the quantity there.
/// </summary>
public sealed record BookLevel(decimal Price, decimal Size);

/// <summary>
///     The book of a pair at a moment (change use-live-book-in-candidate-pilot, design.md, decisions 1 and 5): the bids from the
///     best down, the asks from the best up, the time of the exchange of its last change and when the process read it from
///     the live subscription. The pilot keeps it with the attempt at the decision, the entry and the exit.
/// </summary>
public sealed record OrderBookSnapshot(
    string Symbol,
    IReadOnlyList<BookLevel> Bids,
    IReadOnlyList<BookLevel> Asks,
    DateTimeOffset ExchangeAt,
    DateTimeOffset ReceivedAt)
{
    public decimal? BestBid => Bids.Count > 0 ? Bids[0].Price : null;

    public decimal? BestAsk => Asks.Count > 0 ? Asks[0].Price : null;

    /// <summary>
    ///     The book with at most <paramref name="depth" /> levels a side.
    /// </summary>
    public OrderBookSnapshot Top(int depth)
    {
        return Bids.Count <= depth && Asks.Count <= depth ? this : this with { Bids = [.. Bids.Take(depth)], Asks = [.. Asks.Take(depth)] };
    }

    /// <summary>
    ///     Two books are equal by their levels too, not by the lists that hold them.
    /// </summary>
    public bool Equals(OrderBookSnapshot? other)
    {
        return other is not null && Symbol == other.Symbol && ExchangeAt == other.ExchangeAt && ReceivedAt == other.ReceivedAt && Bids.SequenceEqual(other.Bids) && Asks.SequenceEqual(other.Asks);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Symbol, ExchangeAt, ReceivedAt, Bids.Count, Asks.Count);
    }
}

/// <summary>
///     The virtual execution of a quantity over the visible depth of one side: the average price, the best price of that side
///     and whether the depth covered the whole quantity.
/// </summary>
public sealed record BookFill(decimal Average, decimal Best, bool Covered);
