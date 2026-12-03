namespace ProfitFox.Domain.ValueObjects.Market;

/// <summary>
///     The event «памп» of a crypto pair (change add-pump-events, spec pump-events «Событие „памп“»): a mark of the market,
///     not an idea — no entry, stop, target or term.
/// </summary>
/// <param name="Symbol">The pair.</param>
/// <param name="Moment">The close of the minute the rule held on.</param>
/// <param name="Price">The close of that minute.</param>
/// <param name="Rise">The rise of the close over the window, as a fraction: <c>0.34</c> for 34 %.</param>
/// <param name="Turnover">The turnover of the pair over the window ending with that minute, in USDT.</param>
public sealed record PumpEvent(string Symbol, DateTimeOffset Moment, decimal Price, decimal Rise, decimal Turnover);
