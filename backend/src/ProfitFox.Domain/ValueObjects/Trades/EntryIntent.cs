using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Domain.ValueObjects.Trades;

/// <summary>
///     What an entry goes into (change add-manual-trades, design.md, decision 3): the pair, the side, the stop and the target in
///     prices — null for none —, the end — null for none —, and the idea, null for an entry by hand without one.
/// </summary>
public sealed record EntryIntent(string Symbol, TradeSide Side, decimal? Stop, decimal? Target, DateTimeOffset? Until, Idea? Idea)
{
    /// <summary>
    ///     The entry into <paramref name="idea" />: its pair and side, its levels as <see cref="EntryCalculator.Levels" /> gives
    ///     them, and its end.
    /// </summary>
    public static EntryIntent Of(Idea idea)
    {
        (_, decimal? stop, decimal? target) = EntryCalculator.Levels(idea);
        TradeSide side = idea.Side == EntrySide.Long ? TradeSide.Long : TradeSide.Short;
        return new EntryIntent(idea.Symbol, side, stop, target, idea.Until ?? idea.Moment + idea.After, idea);
    }

    /// <summary>
    ///     The entry by hand without an idea (spec manual-trades): the stop, the target and the end as the owner typed them.
    /// </summary>
    public static EntryIntent Manual(string symbol, TradeSide side, decimal? stop, decimal? target, DateTimeOffset? until)
    {
        return new EntryIntent(symbol, side, stop, target, until, null);
    }
}
