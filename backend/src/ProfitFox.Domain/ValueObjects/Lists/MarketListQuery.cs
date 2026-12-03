using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Domain.ValueObjects.Lists;

/// <summary>
///     What the list of pairs of the market is asked for (spec market-overview «Список пар рынка»): the page, a part of the
///     symbol, only pairs with an open idea, the strategy and the timeframe of an open idea, the conditions of a saved
///     filter, and the kind of the pair — every kind when null (change add-instrument-kind-filter, decision 4). Change
///     add-pump-events (design.md, decision 9): only pairs with an event of the pump after <see cref="PumpSince" />, and the
///     moment the events of the column «Памп» count from — now less the showing of the settings; null — no pair has one.
/// </summary>
public sealed record MarketListQuery(
    ListOrder Order,
    string? Search = null,
    bool IdeasOnly = false,
    string? Strategy = null,
    string? Timeframe = null,
    IReadOnlyList<FilterCondition>? Conditions = null,
    InstrumentKind? Kind = null,
    bool PumpsOnly = false,
    DateTimeOffset? PumpSince = null);
