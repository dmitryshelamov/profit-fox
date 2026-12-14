using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Ports.MarketData.Feed;

/// <summary>
///     The set of pairs the feeds are kept for now (spec market-history «Набор пар»), read again at least once an hour; a pair
///     that left it is no longer told. The set of shares comes apart in <see cref="Shares" /> (change add-moex-shares,
///     design.md, decision 8), empty while the shares are off: a share is no pair.
/// </summary>
public sealed record MarketPairs(IReadOnlyList<Instrument> Pairs) : MarketEvent
{
    public IReadOnlyList<Instrument> Shares { get; init; } = [];
}
